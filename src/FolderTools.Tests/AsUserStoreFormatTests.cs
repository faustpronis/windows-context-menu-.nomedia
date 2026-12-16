using System.Collections.Generic;
using System.Linq;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    public class AsUserStoreFormatTests
    {
        [Theory]
        [InlineData("exe", ".exe")]
        [InlineData(".EXE", ".exe")]
        [InlineData("  .Ps1 ", ".ps1")]
        [InlineData(".", "")]
        [InlineData("   ", "")]
        [InlineData(null, "")]
        public void Normalize_AddsDotAndLowercases(string? input, string expected)
        {
            Assert.Equal(expected, AsUserStoreFormat.Normalize(input));
        }

        [Fact]
        public void NormalizeList_SplitsDropsEmptiesAndDeduplicates()
        {
            IReadOnlyList<string> list = AsUserStoreFormat.NormalizeList("EXE;.bat;; .ps1 ;.BAT");
            Assert.Equal(new[] { ".exe", ".bat", ".ps1" }, list.ToArray());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void NormalizeList_WhenBlank_ReturnsEmpty(string? stored)
        {
            Assert.Empty(AsUserStoreFormat.NormalizeList(stored));
        }

        [Fact]
        public void Join_RoundTripsThroughNormalizeList()
        {
            string stored = AsUserStoreFormat.Join(new[] { "EXE", ".bat", "", "exe" });
            Assert.Equal(".exe;.bat", stored);
            Assert.Equal(new[] { ".exe", ".bat" }, AsUserStoreFormat.NormalizeList(stored).ToArray());
        }

        [Fact]
        public void FormatApp_KeepsPathIntactWhenLabelHasSeparator()
        {
            string line = AsUserStoreFormat.FormatApp("7-Zip|Files", @"C:\Tools\7-Zip\7zFM.exe");
            Assert.True(AsUserStoreFormat.TryParseApp(line, out string label, out string path));
            Assert.Equal("7-Zip Files", label);
            Assert.Equal(@"C:\Tools\7-Zip\7zFM.exe", path);
        }

        [Fact]
        public void FormatApp_WhenLabelBlank_TakesFileName()
        {
            Assert.True(AsUserStoreFormat.TryParseApp(
                AsUserStoreFormat.FormatApp("", @"C:\Windows\notepad.exe"), out string label, out string _));
            Assert.Equal("notepad", label);
        }

        [Fact]
        public void TryParseApp_WithoutSeparator_TreatsLineAsPath()
        {
            Assert.True(AsUserStoreFormat.TryParseApp(@"C:\Windows\write.exe", out string label, out string path));
            Assert.Equal("write", label);
            Assert.Equal(@"C:\Windows\write.exe", path);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("|")]
        [InlineData("Notepad|")]
        public void TryParseApp_WithoutPath_Fails(string line)
        {
            Assert.False(AsUserStoreFormat.TryParseApp(line, out string _, out string _));
        }
    }
}
