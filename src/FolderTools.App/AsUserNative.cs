using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;

namespace FolderTools.App
{
    /// <summary>
    /// The only place that touches process creation. A normal account goes through
    /// CreateProcessWithLogonW, which asks for no privileges of its own and therefore works from
    /// an Explorer-launched process. Built-in accounts have no usable password, so their token is
    /// copied from a process that already owns it (wininit.exe, a matching svchost.exe, the
    /// TrustedInstaller worker), the copy is moved into the interactive session and started. That
    /// needs SeDebugPrivilege, hence an elevated caller.
    /// </summary>
    internal static class AsUserNative
    {
        private const uint TokenDuplicate = 0x0002;
        private const uint TokenQuery = 0x0008;
        private const uint TokenQuerySource = 0x0004;
        private const uint TokenAssignPrimary = 0x0001;
        private const uint TokenAdjustDefault = 0x0080;
        private const uint TokenAdjustSessionId = 0x0100;
        private const uint TokenAdjustPrivileges = 0x0020;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;
        private const int TokenUser = 1;
        private const int TokenSessionId = 12;
        private const uint LogonWithProfile = 0x00000001;
        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const int CredUiGeneralOk = 0x00000001;
        private const int PackCredentialsUnicode = 1;
        private const uint PrivilegeEnabled = 0x00000002;

        public static bool IsElevated
        {
            get
            {
                try
                {
                    using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    {
                        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>EnableLUA = 0 means the split-token filter is off, so elevation is silent.</summary>
        public static bool UserAccountControlEnabled
        {
            get
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
                    {
                        object? value = key == null ? null : key.GetValue("EnableLUA");
                        return value == null || Convert.ToInt32(value) != 0;
                    }
                }
                catch (Exception)
                {
                    return true;
                }
            }
        }

        public static string BuildCommandLine(string program, string arguments)
        {
            return string.IsNullOrWhiteSpace(arguments)
                ? "\"" + program + "\""
                : "\"" + program + "\" " + arguments;
        }

        public static bool LaunchWithLogon(
            string user, string? domain, string? password, string program, string arguments,
            string? workingDirectory, out string error)
        {
            var command = new StringBuilder(BuildCommandLine(program, arguments));
            var startup = new STARTUPINFO { cb = (uint)Marshal.SizeOf(typeof(STARTUPINFO)), lpDesktop = @"winsta0\default" };

            if (CreateProcessWithLogonW(user, domain, password, LogonWithProfile, program, command,
                    CreateUnicodeEnvironment, workingDirectory, startup, out PROCESS_INFORMATION info))
            {
                CloseHandle(info.hProcess);
                CloseHandle(info.hThread);
                error = string.Empty;
                return true;
            }

            error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            return false;
        }

        public static bool LaunchWithCopiedToken(
            SecurityIdentifier target, string program, string arguments, string? workingDirectory, out string error)
        {
            error = string.Empty;

            if (!EnableDebugPrivilege(out error))
            {
                return false;
            }

            int processId = FindProviderProcess(target, out error);
            if (processId == 0 && StartTrustedInstallerService(target))
            {
                processId = FindProviderProcess(target, out error);
            }

            if (processId == 0)
            {
                return false;
            }

            if (!OpenProcess(ProcessQueryLimitedInformation, false, processId, out IntPtr provider))
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }

            try
            {
                if (!OpenProcessToken(provider, TokenDuplicate | TokenQuery | TokenQuerySource, out IntPtr token))
                {
                    error = "Токен процесса " + processId + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return false;
                }

                try
                {
                    uint access = TokenAssignPrimary | TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAdjustSessionId;
                    if (!DuplicateTokenEx(token, access, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out IntPtr primary))
                    {
                        error = "Дублировать токен: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                        return false;
                    }

                    try
                    {
                        int session = WTSGetActiveConsoleSessionId();
                        if (!SetTokenInformation(primary, TokenSessionId, ref session, sizeof(int)))
                        {
                            error = "Перенести в сессию " + session + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                            return false;
                        }

                        var command = new StringBuilder(BuildCommandLine(program, arguments));
                        var startup = new STARTUPINFO
                        {
                            cb = (uint)Marshal.SizeOf(typeof(STARTUPINFO)),
                            lpDesktop = @"winsta0\default"
                        };

                        if (!CreateProcessWithTokenW(primary, LogonWithProfile, program, command,
                                CreateUnicodeEnvironment, IntPtr.Zero, workingDirectory, ref startup,
                                out PROCESS_INFORMATION info))
                        {
                            error = "Запуск от " + Describe(target) + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                            return false;
                        }

                        CloseHandle(info.hProcess);
                        CloseHandle(info.hThread);
                        return true;
                    }
                    finally
                    {
                        CloseHandle(primary);
                    }
                }
                finally
                {
                    CloseHandle(token);
                }
            }
            finally
            {
                CloseHandle(provider);
            }
        }

        /// <summary>The standard Windows credential dialog; false means the user cancelled.</summary>
        public static bool PromptForCredentials(string targetName, out string user, out string? domain, out string? password)
        {
            user = string.Empty;
            domain = password = null;

            var info = new CredUIInfo
            {
                cbSize = Marshal.SizeOf(typeof(CredUIInfo)),
                hwndParent = IntPtr.Zero,
                messageText = "Учётные данные для запуска от имени " + targetName,
                captionText = "FolderTools"
            };

            int package = PackCredentialsUnicode;
            int length = 0;
            bool saved = false;
            IntPtr buffer = IntPtr.Zero;
            int code = CredUIPromptForWindowsCredentials(ref info, 0, ref package, IntPtr.Zero, 0,
                ref buffer, ref length, ref saved, CredUiGeneralOk);

            if (code != 0)
            {
                if (buffer != IntPtr.Zero)
                {
                    CoTaskMemFree(buffer);
                }

                return false;
            }

            try
            {
                var name = new StringBuilder(256);
                int nameLength = name.Capacity;
                var machine = new StringBuilder(256);
                int machineLength = machine.Capacity;
                var secret = new StringBuilder(512);
                int secretLength = secret.Capacity;

                if (!CredUnPackAuthenticationBuffer(PackCredentialsUnicode, buffer, length, name, ref nameLength,
                        machine, ref machineLength, secret, ref secretLength))
                {
                    return false;
                }

                user = name.ToString();
                domain = machine.ToString();
                password = secret.ToString();
                return user.Length > 0;
            }
            finally
            {
                CoTaskMemFree(buffer);
            }
        }

        public static string Describe(SecurityIdentifier sid)
        {
            try
            {
                return sid.Translate(typeof(NTAccount)).Value;
            }
            catch (Exception)
            {
                return sid.Value;
            }
        }

        /// <summary>A menu entry carries the SID as text; a malformed one must not throw.</summary>
        public static bool TryReadSid(string sid, out SecurityIdentifier parsed)
        {
            parsed = null;
            try
            {
                parsed = new SecurityIdentifier(sid);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void SplitQualified(string qualified, out string domain, out string user)
        {
            int separator = qualified.LastIndexOf('\\');
            domain = separator > 0 ? qualified.Substring(0, separator) : ".";
            user = separator >= 0 ? qualified.Substring(separator + 1) : qualified;
        }

        private static bool EnableDebugPrivilege(out string error)
        {
            error = string.Empty;

            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TokenQuery | TokenAdjustPrivileges, out IntPtr token))
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }

            try
            {
                if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out long luid))
                {
                    error = "SeDebugPrivilege: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return false;
                }

                var privileges = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Attributes = PrivilegeEnabled,
                    Luid = luid
                };

                if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
                {
                    error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return false;
                }

                switch (Marshal.GetLastWin32Error())
                {
                    case 0:
                        return true;
                    case 1300:
                        error = "Нужны права администратора: SeDebugPrivilege не выдана.";
                        return false;
                    case 1301:
                        error = "Привилегия SeDebugPrivilege отключена политикой.";
                        return false;
                    default:
                        error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                        return false;
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }

        private static int FindProviderProcess(SecurityIdentifier target, out string error)
        {
            error = "Не найден процесс от имени " + Describe(target)
                    + ". Для TrustedInstaller служба TrustedInstaller должна быть запущена.";

            foreach (Process process in Process.GetProcesses())
            {
                try
                {
                    if (!OpenProcess(ProcessQueryLimitedInformation, false, process.Id, out IntPtr handle))
                    {
                        continue;
                    }

                    try
                    {
                        if (!OpenProcessToken(handle, TokenQuery, out IntPtr token))
                        {
                            continue;
                        }

                        try
                        {
                            if (string.Equals(TokenSid(token), target.Value, StringComparison.OrdinalIgnoreCase))
                            {
                                error = string.Empty;
                                return process.Id;
                            }
                        }
                        finally
                        {
                            CloseHandle(token);
                        }
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
                catch (Exception)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }

            return 0;
        }

        private static string? TokenSid(IntPtr token)
        {
            int size = Marshal.SizeOf(typeof(TOKEN_USER)) + 68;
            IntPtr buffer = Marshal.AllocHGlobal(size);

            try
            {
                if (!GetTokenInformation(token, TokenUser, buffer, size, out int _))
                {
                    return null;
                }

                IntPtr sid = Marshal.ReadIntPtr(buffer);
                return sid == IntPtr.Zero ? null : new SecurityIdentifier(sid).Value;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static bool StartTrustedInstallerService(SecurityIdentifier target)
        {
            if (!target.Value.StartsWith("S-1-5-80-", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            try
            {
                using (var controller = new ServiceController("TrustedInstaller"))
                {
                    if (controller.Status != ServiceControllerStatus.Running)
                    {
                        controller.Start();
                        controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                    }

                    return true;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Служба TrustedInstaller", ex);
                return false;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public uint cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_USER
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public long Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CredUIInfo
        {
            public int cbSize;
            public IntPtr hwndParent;
            [MarshalAs(UnmanagedType.LPWStr)] public string? messageText;
            [MarshalAs(UnmanagedType.LPWStr)] public string? captionText;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr existing, uint access, IntPtr security, int impersonation, int type, out IntPtr duplicated);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetTokenInformation(IntPtr token, int informationClass, ref int information, int length);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(
            IntPtr token, int informationClass, IntPtr information, int length, out int returned);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr token, bool disable, ref TOKEN_PRIVILEGES privileges, int length, IntPtr previous, IntPtr returned);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool OpenProcess(uint access, bool inherit, int processId, out IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern int WTSGetActiveConsoleSessionId();

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessWithLogonW(
            string user, string? domain, string? password, uint logonFlags, string? applicationName,
            StringBuilder commandLine, uint creationFlags, string? workingDirectory,
            STARTUPINFO startupInfo, out PROCESS_INFORMATION information);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessWithTokenW(
            IntPtr token, uint logonFlags, string? applicationName, StringBuilder commandLine, uint creationFlags,
            IntPtr environment, string? workingDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION information);

        [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int CredUIPromptForWindowsCredentials(
            ref CredUIInfo info, int authError, ref int authPackage, IntPtr credentialsIn, int credentialsInLength,
            ref IntPtr credentialsOut, ref int credentialsOutLength,
            [MarshalAs(UnmanagedType.Bool)] ref bool persist, int flags);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredUnPackAuthenticationBuffer(
            int flags, IntPtr buffer, int bufferLength, StringBuilder userName, ref int userLength,
            StringBuilder domainName, ref int domainLength, StringBuilder password, ref int passwordLength);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr buffer);
    }
}
