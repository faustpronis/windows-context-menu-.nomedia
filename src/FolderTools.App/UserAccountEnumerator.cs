using System;
using System.Collections.Generic;
using System.DirectoryServices.AccountManagement;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FolderTools.Core;

namespace FolderTools.App
{
    /// <summary>
    /// The account list the menu and the launcher share: local accounts a person can log on with,
    /// plus the built-in identities NetUserEnum never reports (myself, SYSTEM, the two service
    /// accounts, TrustedInstaller). SAM gives the "password not required" flag, which is what
    /// decides whether the credential dialog is shown; when SAM is blocked the fallback lists
    /// names only and the launcher asks for credentials.
    /// </summary>
    internal static class UserAccountEnumerator
    {
        private const int FilterNormalAccount = 0x00000002;
        private const int MoreData = 234;

        public static IReadOnlyList<UserAccount> Collect()
        {
            UserAccount? current = TryCurrent();
            var accounts = new List<UserAccount>();

            if (current != null)
            {
                accounts.Add(current);
            }

            accounts.AddRange(WellKnown(current));
            accounts.AddRange(LocalAccounts(current));
            return UserAccount.Order(accounts);
        }

        private static UserAccount? TryCurrent()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    SecurityIdentifier sid = identity.User;
                    string qualified = sid.Translate(typeof(NTAccount)).Value;
                    int separator = qualified.LastIndexOf('\\');
                    string name = separator >= 0 ? qualified.Substring(separator + 1) : qualified;
                    return new UserAccount(name, name + " (текущий вход)", sid.Value,
                        UserAccountKind.Current, false);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Текущая учётная запись", ex);
                return null;
            }
        }

        private static IEnumerable<UserAccount> WellKnown(UserAccount? current)
        {
            yield return BuiltIn(WellKnownSidType.LocalSystemSid, "SYSTEM", current);
            yield return BuiltIn(WellKnownSidType.LocalServiceSid, "LOCAL SERVICE", current);
            yield return BuiltIn(WellKnownSidType.NetworkServiceSid, "NETWORK SERVICE", current);

            UserAccount? trustedInstaller = TryTrustedInstaller();
            if (trustedInstaller != null)
            {
                yield return trustedInstaller;
            }
        }

        private static UserAccount BuiltIn(WellKnownSidType type, string fallback, UserAccount? current)
        {
            SecurityIdentifier sid = new SecurityIdentifier(type, null);
            string label;

            try
            {
                label = sid.Translate(typeof(NTAccount)).Value;
            }
            catch (Exception)
            {
                label = fallback;
            }

            return new UserAccount(fallback, label, sid.Value,
                UserAccount.ClassifySid(sid.Value, current == null ? null : current.Sid, fallback), false);
        }

        /// <summary>By name, because the sub-authorities of that SID are not documented constants.</summary>
        private static UserAccount? TryTrustedInstaller()
        {
            try
            {
                var account = new NTAccount("NT SERVICE\\TrustedInstaller");
                SecurityIdentifier sid = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
                return new UserAccount("TrustedInstaller", account.Value, sid.Value,
                    UserAccountKind.TrustedInstaller, false);
            }
            catch (Exception ex)
            {
                AppLogger.Error("TrustedInstaller", ex);
                return null;
            }
        }

        private static IEnumerable<UserAccount> LocalAccounts(UserAccount? current)
        {
            List<UserAccount> fromSam = LocalAccountsFromSam(current);
            return fromSam.Count > 0 ? fromSam : LocalAccountsFromNetApi(current);
        }

        private static List<UserAccount> LocalAccountsFromSam(UserAccount? current)
        {
            var list = new List<UserAccount>();

            try
            {
                using (var context = new PrincipalContext(ContextType.Machine))
                using (var probe = new UserPrincipal(context))
                using (var searcher = new PrincipalSearcher(probe))
                {
                    foreach (Principal found in searcher.FindAll())
                    {
                        var principal = found as UserPrincipal;
                        if (principal == null)
                        {
                            found.Dispose();
                            continue;
                        }

                        try
                        {
                            if (principal.Sid == null || principal.Enabled == false)
                            {
                                continue;
                            }

                            string sid = principal.Sid.Value;
                            if (current != null && string.Equals(sid, current.Sid, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string name = string.IsNullOrWhiteSpace(principal.SamAccountName)
                                ? principal.Name ?? "user"
                                : principal.SamAccountName;
                            string display = string.IsNullOrWhiteSpace(principal.DisplayName)
                                ? principal.Sid.Translate(typeof(NTAccount)).Value
                                : principal.DisplayName;

                            list.Add(new UserAccount(name, display, sid,
                                UserAccount.ClassifySid(sid, current == null ? null : current.Sid, name),
                                principal.PasswordNotRequired != true));
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Error("Учётная запись " + (principal.SamAccountName ?? "?"), ex);
                        }
                        finally
                        {
                            if (!ReferenceEquals(principal, found))
                            {
                                found.Dispose();
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Перечисление локальных учётных записей", ex);
                list.Clear();
            }

            return list;
        }

        private static List<UserAccount> LocalAccountsFromNetApi(UserAccount? current)
        {
            var list = new List<UserAccount>();
            int resume = 0;

            try
            {
                while (true)
                {
                    int status = NetUserEnum(null, 0, FilterNormalAccount, out IntPtr buffer,
                        -1, out int read, out int total, ref resume);

                    if (status != 0 && status != MoreData)
                    {
                        break;
                    }

                    try
                    {
                        for (int index = 0; index < read; index++)
                        {
                            string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, index * IntPtr.Size));
                            if (string.IsNullOrWhiteSpace(name))
                            {
                                continue;
                            }

                            list.Add(new UserAccount(name, name, SidOf(name), UserAccountKind.Regular, true));
                        }
                    }
                    finally
                    {
                        NetApiBufferFree(buffer);
                    }

                    if (status == 0 || read == 0)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("NetUserEnum", ex);
            }

            string? currentSid = current == null ? null : current.Sid;
            list.RemoveAll(account => currentSid != null
                && account.Sid.Equals(currentSid, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private static string SidOf(string accountName)
        {
            try
            {
                return new NTAccount(accountName).Translate(typeof(SecurityIdentifier)).Value;
            }
            catch (Exception ex)
            {
                AppLogger.Error("SID для " + accountName, ex);
                return "S-1-0-0";
            }
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserEnum(
            string? serverName, int level, int filter, out IntPtr buffer,
            int preferredLength, out int entriesRead, out int totalEntries, ref int resumeHandle);

        [DllImport("netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);
    }
}
