using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using OmsiMapEditor.UI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Verifies that the Signal Wizard's installation .sco head scan and cross-map reference usage scan
    /// are pure C# (no Unity main-thread API calls) and produce identical results when run on a background Task.
    /// </summary>
    public sealed class SignalWizardAsyncTests
    {
        private string tempRoot;

        [SetUp]
        public void SetUp()
        {
            tempRoot = Path.Combine(Path.GetTempPath(), "omsi-signal-wizard-async-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
        }

        [TearDown]
        public void TearDown()
        {
            if (tempRoot != null && Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, true);
        }

        [Test]
        public void FindSignalHeadTypesMatchesBetweenSyncAndBackgroundTask()
        {
            var headDir = Path.Combine(tempRoot, "Sceneryobjects", "Signals");
            Directory.CreateDirectory(headDir);
            WriteAscii(Path.Combine(headDir, "ampel_kfz.sco"), "[friendlyname]\r\nCar Head\r\n[trafficlight]\r\n[script]\r\n1\r\nampel1.osc\r\n");
            WriteAscii(Path.Combine(headDir, "ampel_ped.sco"), "[friendlyname]\r\nPed Head\r\n[trafficlight]\r\n[script]\r\n1\r\nampel2.osc\r\n");
            WriteAscii(Path.Combine(headDir, "mast.sco"), "[friendlyname]\r\nMast\r\n[mesh]\r\nmast.o3d\r\n");

            var syncWarnings = new List<string>();
            var syncTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var syncHeads = EditorShellBootstrap.FindSignalHeadTypes(tempRoot, syncWarnings, syncTexts);

            var bgResult = Task.Run(() =>
            {
                var warnings = new List<string>();
                var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var heads = EditorShellBootstrap.FindSignalHeadTypes(tempRoot, warnings, texts);
                return (Heads: heads, Warnings: warnings, Texts: texts);
            }).GetAwaiter().GetResult();

            CollectionAssert.AreEquivalent(
                new[] { @"Sceneryobjects\Signals\ampel_kfz.sco", @"Sceneryobjects\Signals\ampel_ped.sco" },
                bgResult.Heads);
            CollectionAssert.AreEquivalent(syncHeads, bgResult.Heads);
            Assert.AreEqual(syncWarnings.Count, bgResult.Warnings.Count);
            Assert.AreEqual(2, bgResult.Texts.Count);
            Assert.IsTrue(bgResult.Texts[@"Sceneryobjects\Signals\ampel_kfz.sco"].Contains("ampel1.osc"));
        }

        [Test]
        public void ReferenceUsageMatchesBetweenSyncAndBackgroundTask()
        {
            var openMap = Path.Combine(tempRoot, "maps", "MyNewMap");
            var smallRefMap = Path.Combine(tempRoot, "maps", "SmallRef");
            var largeRefMap = Path.Combine(tempRoot, "maps", "LargeRef");
            Directory.CreateDirectory(openMap);
            Directory.CreateDirectory(smallRefMap);
            Directory.CreateDirectory(largeRefMap);

            const string headPath = @"Sceneryobjects\Signals\ampel_kfz.sco";
            const string mastPath = @"Sceneryobjects\Signals\mast.sco";

            WriteAscii(Path.Combine(openMap, "tile_0_0.map"), "[object]\r\n0\r\n" + mastPath + "\r\n1\r\n10.0\r\n20.0\r\n0.0\r\n90.0\r\n");
            WriteAscii(Path.Combine(smallRefMap, "tile_0_0.map"),
                "[object]\r\n0\r\n" + headPath + "\r\n1\r\n10.0\r\n20.0\r\n3.2\r\n90.0\r\n" +
                "[object]\r\n0\r\n" + mastPath + "\r\n2\r\n10.0\r\n20.0\r\n0.0\r\n90.0\r\n");
            WriteAscii(Path.Combine(largeRefMap, "tile_0_0.map"), "[object]\r\n0\r\n" + headPath + "\r\n1\r\n5.0\r\n5.0\r\n3.0\r\n0.0\r\n");
            WriteAscii(Path.Combine(largeRefMap, "tile_1_0.map"), "[object]\r\n0\r\n" + headPath + "\r\n2\r\n5.0\r\n5.0\r\n3.0\r\n0.0\r\n");

            var isHead = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { headPath };

            var syncUsage = EditorShellBootstrap.ReferenceUsage(tempRoot, openMap, isHead, out var syncInfo);
            var bgResult = Task.Run(() =>
            {
                var usage = EditorShellBootstrap.ReferenceUsage(tempRoot, openMap, isHead, out var info);
                return (Usage: usage, Info: info);
            }).GetAwaiter().GetResult();

            Assert.IsNotNull(syncUsage);
            Assert.IsNotNull(bgResult.Usage);
            Assert.AreEqual("SmallRef", bgResult.Usage.MapName);
            Assert.AreEqual(syncUsage.MapName, bgResult.Usage.MapName);
            Assert.AreEqual(syncInfo, bgResult.Info);
            Assert.IsNotNull(bgResult.Info);
            Assert.AreEqual(1, bgResult.Usage.Heads[headPath]);
            Assert.AreEqual(1, bgResult.Usage.Masts.Count);
            Assert.AreEqual(mastPath, bgResult.Usage.Masts[0].AssetPath);
            Assert.AreEqual(3.2, bgResult.Usage.Masts[0].Drop, 1e-6);
            Assert.AreEqual(0.0, bgResult.Usage.Masts[0].Turn, 1e-6);
        }

        [Test]
        public void NullOrMissingDirectoriesReturnEmptyWithoutThrowing()
        {
            var result = Task.Run(() =>
            {
                var headsNull = EditorShellBootstrap.FindSignalHeadTypes(null);
                var headsMissing = EditorShellBootstrap.FindSignalHeadTypes(tempRoot);
                var usageNull = EditorShellBootstrap.ReferenceUsage(null, null, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var infoNull);
                var usageMissing = EditorShellBootstrap.ReferenceUsage(tempRoot, Path.Combine(tempRoot, "maps", "Open"),
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var infoMissing);
                return (headsNull, headsMissing, usageNull, infoNull, usageMissing, infoMissing);
            }).GetAwaiter().GetResult();

            Assert.IsEmpty(result.headsNull);
            Assert.IsEmpty(result.headsMissing);
            Assert.IsNull(result.usageNull);
            Assert.IsNull(result.infoNull);
            Assert.IsNull(result.usageMissing);
            Assert.IsNull(result.infoMissing);
        }

        private static void WriteAscii(string path, string content)
        {
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes(content));
        }
    }
}
