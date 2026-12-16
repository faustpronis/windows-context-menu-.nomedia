using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FolderTools.Core
{
    /// <summary>How an account has to be started; it decides the credential prompt rule.</summary>
    public enum UserAccountKind
    {
        Current,
        TrustedInstaller,
        System,
        Service,
        Regular
    }

    /// <summary>
    /// One Windows account the menu can launch a program as. Well-known accounts are recognised by
    /// SID rather than by name: a localized system shows Russian display names while the SIDs stay
    /// the same, and the cascade has to keep a fixed order.
    /// </summary>
    public sealed class UserAccount
    {
        public const string LocalSystemSid = "S-1-5-18";
        public const string LocalServiceSid = "S-1-5-19";
        public const string NetworkServiceSid = "S-1-5-20";
        public const string TrustedInstallerSidPrefix = "S-1-5-80-";

        public UserAccount(string name, string displayName, string sid, UserAccountKind kind, bool hasPassword)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Account name must not be empty.", nameof(name));
            }

            if (string.IsNullOrWhiteSpace(sid))
            {
                throw new ArgumentException("Account SID must not be empty.", nameof(sid));
            }

            Name = name.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Name : displayName.Trim();
            Sid = sid.Trim().ToUpperInvariant();
            Kind = kind;
            HasPassword = hasPassword;
        }

        /// <summary>Account name without a domain prefix.</summary>
        public string Name { get; }

        /// <summary>Text shown in the menu.</summary>
        public string DisplayName { get; }

        /// <summary>Stable identity; a command line carries the SID, never a bare name.</summary>
        public string Sid { get; }

        public UserAccountKind Kind { get; }

        /// <summary>Whether a password is set; an empty one means the prompt can be skipped.</summary>
        public bool HasPassword { get; }

        /// <summary>
        /// A prompt is needed for a normal account with a password. The current user and the
        /// built-in service accounts are excluded: the first is already us, the others are reached
        /// by duplicating a token, which asks for no credentials at all.
        /// </summary>
        public bool NeedsCredentialPrompt
        {
            get
            {
                switch (Kind)
                {
                    case UserAccountKind.Current:
                    case UserAccountKind.System:
                    case UserAccountKind.Service:
                    case UserAccountKind.TrustedInstaller:
                        return false;
                    default:
                        return HasPassword;
                }
            }
        }

        public static UserAccountKind ClassifySid(string sid, string? currentSid, string? name)
        {
            string normalized = (sid ?? string.Empty).Trim().ToUpperInvariant();
            string current = (currentSid ?? string.Empty).Trim().ToUpperInvariant();

            if (current.Length > 0 && string.Equals(normalized, current, StringComparison.Ordinal))
            {
                return UserAccountKind.Current;
            }

            if (string.Equals(normalized, LocalSystemSid, StringComparison.Ordinal))
            {
                return UserAccountKind.System;
            }

            if (string.Equals(normalized, LocalServiceSid, StringComparison.Ordinal)
                || string.Equals(normalized, NetworkServiceSid, StringComparison.Ordinal))
            {
                return UserAccountKind.Service;
            }

            if (normalized.StartsWith(TrustedInstallerSidPrefix, StringComparison.Ordinal))
            {
                return UserAccountKind.TrustedInstaller;
            }

            if (string.Equals((name ?? string.Empty).Trim(), "TrustedInstaller", StringComparison.OrdinalIgnoreCase))
            {
                return UserAccountKind.TrustedInstaller;
            }

            return UserAccountKind.Regular;
        }

        /// <summary>
        /// Menu order: myself first, then TrustedInstaller and the system accounts people ask for,
        /// then every real account by display name so the cascade does not reshuffle per launch.
        /// </summary>
        public static IReadOnlyList<UserAccount> Order(IEnumerable<UserAccount> accounts)
        {
            if (accounts == null)
            {
                throw new ArgumentNullException(nameof(accounts));
            }

            return accounts
                .GroupBy(account => account.Sid, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(account => Rank(account.Kind))
                .ThenBy(account => account.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Registry key name for one account. The ordinal prefix keeps the cascade order fixed and
        /// stops two names differing only in punctuation from sharing a key.
        /// </summary>
        public static string VerbKeyName(UserAccount account, int ordinal)
        {
            if (account == null)
            {
                throw new ArgumentNullException(nameof(account));
            }

            string letters = new string(account.Name
                .Where(char.IsLetterOrDigit)
                .Select(char.ToUpperInvariant)
                .Take(24)
                .ToArray());

            if (letters.Length == 0)
            {
                letters = "ACCOUNT";
            }

            return ordinal.ToString("00", CultureInfo.InvariantCulture) + letters;
        }

        private static int Rank(UserAccountKind kind)
        {
            switch (kind)
            {
                case UserAccountKind.Current: return 0;
                case UserAccountKind.TrustedInstaller: return 1;
                case UserAccountKind.System: return 2;
                case UserAccountKind.Service: return 3;
                default: return 4;
            }
        }
    }
}
