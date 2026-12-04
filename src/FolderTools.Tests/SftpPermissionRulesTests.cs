using System;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    public class SftpPermissionRulesTests
    {
        [Fact]
        public void ParseExtensions_NormalizesAndDeduplicates()
        {
            var result = SftpPermissionRules.ParseExtensions("*.SH; .py,sh\nphp,*.Tar.Gz");

            Assert.Equal(new[] { ".sh", ".py", ".php", ".tar.gz" }, result);
        }

        [Theory]
        [InlineData("../x")]
        [InlineData("*")]
        public void ParseExtensions_RejectsUnsafeOrAmbiguousValues(string value)
        {
            Assert.Throws<FormatException>(() => SftpPermissionRules.ParseExtensions(value));
        }

        [Theory]
        [InlineData("0644", 644)]
        [InlineData("755", 755)]
        [InlineData("0700", 700)]
        [InlineData("0777", 777)]
        public void TryParseMode_AcceptsOctalPermissions(string text, short expected)
        {
            Assert.True(SftpPermissionRules.TryParseMode(text, out short mode));
            Assert.Equal(expected, mode);
        }

        [Theory]
        [InlineData("888")]
        [InlineData("1777")]
        [InlineData("06444")]
        [InlineData("")]
        public void TryParseMode_RejectsInvalidOrSpecialBits(string text)
        {
            Assert.False(SftpPermissionRules.TryParseMode(text, out _));
        }

        [Theory]
        [InlineData("0755", false, "0644")]
        [InlineData("0755", true, "0755")]
        [InlineData("4755", false, "0644")]
        [InlineData("2750", true, "0750")]
        public void InheritMode_UsesParentRwxAndOptionalFileExecuteBits(string parent, bool executable, string expected)
        {
            Assert.Equal(expected, SftpPermissionRules.InheritMode(parent, true, executable));
        }

        [Fact]
        public void InheritMode_DirectoryKeepsRwxButDropsSpecialBits()
        {
            Assert.Equal("0750", SftpPermissionRules.InheritMode("2750", false, false));
        }

        [Fact]
        public void InheritMode_RejectsNonOctalParentMode()
        {
            Assert.Throws<ArgumentException>(() => SftpPermissionRules.InheritMode("08x", true, false));
        }

        [Fact]
        public void ShouldApply_MatchesExtensionCaseInsensitively()
        {
            Assert.True(SftpPermissionRules.ShouldApply("/tmp/deploy.SH", new[] { ".sh" }));
            Assert.False(SftpPermissionRules.ShouldApply("/tmp/deploy.txt", new[] { ".sh" }));
            Assert.True(SftpPermissionRules.ShouldApply("/tmp/archive.tar.gz", new[] { ".tar.gz" }));
        }
    }
}
