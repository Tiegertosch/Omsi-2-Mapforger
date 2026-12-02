using NUnit.Framework;
using OmsiMapEditor.UI;

namespace OmsiMapEditor.Tests
{
    public sealed class LinuxFileDialogTests
    {
        [Test]
        public void OpenTranslatesWindowsFiltersAndKeepsPathsAsSingleArguments()
        {
            var arguments = LinuxFileDialog.FileSelectionArguments(false, "Open \"a map\"",
                "Height maps\0*.png;*.tif;*.tiff\0Map\0global.cfg\0All files\0*.*\0", "/home/map editor/OMSI's maps/");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                "--file-selection", "--title=Open \"a map\"", "--filename=/home/map editor/OMSI's maps/",
                "--file-filter=Height maps | *.[pP][nN][gG] *.[tT][iI][fF] *.[tT][iI][fF][fF]",
                "--file-filter=Map | [gG][lL][oO][bB][aA][lL].[cC][fF][gG]", "--file-filter=All files | *"
            }));
        }

        [Test]
        public void SaveEnablesOverwriteConfirmationAndSuggestsAFileName()
        {
            var arguments = LinuxFileDialog.FileSelectionArguments(true, "Save project", "Projects\0*.omproj\0", "My project.omproj");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                "--file-selection", "--title=Save project", "--save", "--confirm-overwrite", "--filename=My project.omproj",
                "--file-filter=Projects | *.[oO][mM][pP][rR][oO][jJ]"
            }));
        }
    }
}
