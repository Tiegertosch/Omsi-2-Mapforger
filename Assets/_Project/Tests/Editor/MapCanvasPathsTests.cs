using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;
using OmsiMapEditor.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.Tests
{
    public sealed class MapCanvasPathsTests
    {
        private string mapFolder;

        [SetUp]
        public void CreateMap()
        {
            mapFolder = Path.Combine(Path.GetTempPath(), "mapforge-canvas-paths-" + Guid.NewGuid().ToString("N"), "Testmap");
            Directory.CreateDirectory(mapFolder);
            WriteTile("global.cfg", "[map]", "0", "0", "tile_0_0.map", "");
            // 48 m [spline_h] rising from 12 m to 16 m (gradients 0% -> 16%) plus an object crossing for terrain fallback.
            WriteTile("tile_0_0.map", "[version]", "14", "",
                "[spline_h]", "0", @"Splines\elevated.sli", "40", "0", "0", "0", "12", "40", "90", "48", "0", "0", "16", "4", "0", "0", "0", "0", "0", "",
                "[object]", "0", @"Sceneryobjects\crossing.sco", "12", "150", "150", "0", "0", "0", "0", "0", "");
        }

        [TearDown]
        public void DeleteMap()
        {
            var root = Directory.GetParent(mapFolder).FullName;
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        [Test]
        public void SplinePathsStayAtLaneElevationWhileTerrainFallbackPathsFollowTerrain()
        {
            var elevatedProfile = OmsiSplineProfile.Parse(
                Encoding.UTF8.GetBytes("[path]\r\n0\r\n2\r\n0.25\r\n3\r\n0\r\n"), @"Splines\elevated.sli");
            var crossing = OmsiSceneryObject.Parse(
                Encoding.UTF8.GetBytes("[path]\r\n0\r\n0\r\n0\r\n0\r\n0\r\n10\r\n0\r\n0\r\n0\r\n3\r\n0\r\n3\r\n"));

            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            var paths = OmsiMapPaths.OfTile(summary, summary.Tiles[0],
                asset => asset.EndsWith("crossing.sco", StringComparison.OrdinalIgnoreCase) ? crossing : null,
                asset => asset.EndsWith("elevated.sli", StringComparison.OrdinalIgnoreCase) ? elevatedProfile : null);
            OmsiMapPaths.FindOpenEnds(paths);

            var splineIndex = paths.FindIndex(path => path.ElementId == 40);
            var objectIndex = paths.FindIndex(path => path.ElementId == 12);
            Assert.GreaterOrEqual(splineIndex, 0);
            Assert.GreaterOrEqual(objectIndex, 0);

            var terrainHeight = 2f;
            var terrainVersion = 1;
            var canvas = new MapCanvasElement
            {
                GroundHeight = _ => terrainHeight,
                GroundVersion = () => terrainVersion
            };
            canvas.SetMap(summary, false);
            canvas.SetPaths(paths);

            // Initial terrain = 2 m: spline projections (after 0.3 m lift) are 12.55, 14.55, 16.55 m; object path is 2.3 m.
            var splineHeights = canvas.ResolvedPathHeights(splineIndex, terrainVersion, out var splineLow, out var splineHigh);
            Assert.AreEqual(13, splineHeights.Length);
            Assert.AreEqual(12.55f, splineHeights[0] + MapCanvasElement.PathDisplayLift, 1e-4f);
            Assert.AreEqual(14.55f, splineHeights[6] + MapCanvasElement.PathDisplayLift, 1e-4f);
            Assert.AreEqual(16.55f, splineHeights[12] + MapCanvasElement.PathDisplayLift, 1e-4f);
            Assert.AreEqual(12.25f, splineLow, 1e-4f);
            Assert.AreEqual(16.25f, splineHigh, 1e-4f);

            var objectHeights = canvas.ResolvedPathHeights(objectIndex, terrainVersion, out var objLow, out var objHigh);
            Assert.AreEqual(2.3f, objectHeights[0] + MapCanvasElement.PathDisplayLift, 1e-4f);
            Assert.AreEqual(2f, objLow, 1e-4f);
            Assert.AreEqual(2f, objHigh, 1e-4f);

            // Change terrain to 5 m and bump version: spline stays fixed, object path updates.
            terrainHeight = 5f;
            terrainVersion = 2;
            splineHeights = canvas.ResolvedPathHeights(splineIndex, terrainVersion, out splineLow, out splineHigh);
            Assert.AreEqual(12.55f, splineHeights[0] + MapCanvasElement.PathDisplayLift, 1e-4f);
            Assert.AreEqual(14.55f, splineHeights[6] + MapCanvasElement.PathDisplayLift, 1e-4f);
            Assert.AreEqual(16.55f, splineHeights[12] + MapCanvasElement.PathDisplayLift, 1e-4f);

            objectHeights = canvas.ResolvedPathHeights(objectIndex, terrainVersion, out objLow, out objHigh);
            Assert.AreEqual(5.3f, objectHeights[0] + MapCanvasElement.PathDisplayLift, 1e-4f);
            Assert.AreEqual(5f, objLow, 1e-4f);
            Assert.AreEqual(5f, objHigh, 1e-4f);

            // Open-end rings project at the elevated lane endpoints (with single 0.3 m lift), not at terrain height.
            var screen = new Rect(0f, 0f, 1600f, 900f);
            var camera = new MapOrbitCamera(new Vector3(24f, 14.55f, 38f), 0f, 20f, 40f, screen.size);
            Assert.IsTrue(canvas.TryProjectPathOpenEnd(splineIndex, false, camera, terrainVersion, out var startRing));
            Assert.IsTrue(canvas.TryProjectPathOpenEnd(splineIndex, true, camera, terrainVersion, out var endRing));
            Assert.IsTrue(camera.TryProject(new Vector3(0f, 12.55f, 38f), out var expectedStart));
            Assert.IsTrue(camera.TryProject(new Vector3(48f, 16.55f, 38f), out var expectedEnd));
            Assert.AreEqual(expectedStart.x, startRing.x, 1e-3f);
            Assert.AreEqual(expectedStart.y, startRing.y, 1e-3f);
            Assert.AreEqual(expectedEnd.x, endRing.x, 1e-3f);
            Assert.AreEqual(expectedEnd.y, endRing.y, 1e-3f);

            // Camera aimed high so only the elevated spline lies in view (terrain at 2-5 m is below the viewport).
            var highCamera = new MapOrbitCamera(new Vector3(24f, 16f, 38f), 0f, 0f, 12f, screen.size);
            Assert.IsFalse(canvas.IsPathBesideView(splineIndex, highCamera, screen, terrainVersion));
        }

        [TestCase(-45f, -45f)]
        [TestCase(-89f, -89f)]
        [TestCase(-100f, -89f)]
        [TestCase(100f, 89f)]
        public void OrbitPitchAllowsLookingAboveTheHorizon(float pitch, float expected)
        {
            var canvas = new MapCanvasElement();
            canvas.SetOrbit(0f, pitch, 30f);
            Assert.AreEqual(expected, canvas.OrbitPitch);
        }

        [TestCase(75f, 25f, 75f, 25f)]
        [TestCase(-450f, -100f, 270f, -89f)]
        [TestCase(810f, 100f, 90f, 89f)]
        [TestCase(720f, 0f, 0f, 0f)]
        public void LookOrbitInPlacePreservesCameraPosition(float yaw, float pitch, float expectedYaw, float expectedPitch)
        {
            var canvas = new MapCanvasElement();
            canvas.MoveOrbitTarget(new Vector3(120f, 35f, -80f));
            canvas.SetOrbit(35f, 40f, 1200f);
            var cameraMethod = typeof(MapCanvasElement).GetMethod("OrbitCamera",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var before = (MapOrbitCamera)cameraMethod.Invoke(canvas, null);
            var stamp = canvas.CameraStamp;

            canvas.LookOrbitInPlace(yaw, pitch);

            var after = (MapOrbitCamera)cameraMethod.Invoke(canvas, null);
            Assert.AreEqual(expectedYaw, canvas.OrbitYaw);
            Assert.AreEqual(expectedPitch, canvas.OrbitPitch);
            Assert.AreEqual(1200f, canvas.OrbitDistance);
            Assert.Less(Vector3.Distance(before.Position, after.Position), 1e-3f);
            Assert.AreNotEqual(stamp, canvas.CameraStamp);
        }

        [Test]
        public void CameraUsesFreeLookByDefault()
        {
            Assert.IsTrue(new MapCanvasElement().FreeLookCamera);
        }

        [Test]
        public void SetOrbitPreservesTargetAndHeightWhileMovingCamera()
        {
            var canvas = new MapCanvasElement();
            canvas.MoveOrbitTarget(new Vector3(120f, 35f, -80f));
            canvas.SetOrbit(35f, 40f, 1200f);
            var target = canvas.OrbitTarget;
            var height = canvas.OrbitHeight;
            var before = OrbitCameraOf(canvas);
            var stamp = canvas.CameraStamp;

            canvas.SetOrbit(75f, -25f, 1200f);

            Assert.AreEqual(target, canvas.OrbitTarget);
            Assert.AreEqual(height, canvas.OrbitHeight);
            Assert.AreEqual(75f, canvas.OrbitYaw);
            Assert.AreEqual(-25f, canvas.OrbitPitch);
            Assert.AreEqual(1200f, canvas.OrbitDistance);
            Assert.Greater(Vector3.Distance(before.Position, OrbitCameraOf(canvas).Position), 1f);
            Assert.AreNotEqual(stamp, canvas.CameraStamp);
        }

        [Test]
        public void RightPointerDragSwitchesBetweenFreeLookAndOrbitInTheSameDrag()
        {
            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            var canvas = new MapCanvasElement();
            canvas.SetMap(summary, false);
            canvas.ShowArea(summary.Tiles[0], 120f, 80f, 1f);
            canvas.EnterOrbitView();
            canvas.MoveOrbitTarget(new Vector3(0f, 35f, 0f));
            canvas.SetOrbit(35f, 40f, 1200f);
            var position = OrbitCameraOf(canvas).Position;
            var target = canvas.OrbitTarget;

            using (var down = PointerDownEvent.GetPooled(new Event
            {
                type = EventType.MouseDown, button = 1, mousePosition = new Vector2(100f, 100f)
            }))
                InvokePointerHandler(canvas, "OnPointerDown", down);
            try
            {
                MovePointer(canvas, new Vector2(140f, 120f));
                Assert.AreEqual(47f, canvas.OrbitYaw, 1e-4f);
                Assert.AreEqual(46f, canvas.OrbitPitch, 1e-4f);
                Assert.Less(Vector3.Distance(position, OrbitCameraOf(canvas).Position), 1e-3f);
                Assert.Greater(Vector2.Distance(target, canvas.OrbitTarget), 1f);

                canvas.FreeLookCamera = false;
                target = canvas.OrbitTarget;
                var height = canvas.OrbitHeight;
                MovePointer(canvas, new Vector2(160f, 110f));
                Assert.AreEqual(53f, canvas.OrbitYaw, 1e-4f);
                Assert.AreEqual(43f, canvas.OrbitPitch, 1e-4f);
                Assert.AreEqual(target, canvas.OrbitTarget);
                Assert.AreEqual(height, canvas.OrbitHeight);
                Assert.AreEqual(1200f, canvas.OrbitDistance);
                Assert.Greater(Vector3.Distance(position, OrbitCameraOf(canvas).Position), 1f);

                canvas.FreeLookCamera = true;
                position = OrbitCameraOf(canvas).Position;
                MovePointer(canvas, new Vector2(180f, 120f));
                Assert.AreEqual(59f, canvas.OrbitYaw, 1e-4f);
                Assert.AreEqual(46f, canvas.OrbitPitch, 1e-4f);
                Assert.Less(Vector3.Distance(position, OrbitCameraOf(canvas).Position), 1e-3f);
                Assert.Greater(Vector2.Distance(target, canvas.OrbitTarget), 1f);
            }
            finally
            {
                using (var up = PointerUpEvent.GetPooled(new Event
                {
                    type = EventType.MouseUp, button = 1, mousePosition = new Vector2(180f, 120f)
                }))
                    InvokePointerHandler(canvas, "OnPointerUp", up);
            }
        }

        [TestCase(-1, true)]
        [TestCase(0, false)]
        [TestCase(1, true)]
        public void ShellCameraModeLoadsPreferenceAndSynchronizesControls(int preference, bool expectedFreeLook)
        {
            const string preferenceKey = "Mapforge.CameraFreeLook";
            var hadPreference = PlayerPrefs.HasKey(preferenceKey);
            var previousPreference = PlayerPrefs.GetInt(preferenceKey);
            var shellObject = new GameObject("Camera mode integration test");
            shellObject.SetActive(false);
            try
            {
                if (preference < 0)
                    PlayerPrefs.DeleteKey(preferenceKey);
                else
                    PlayerPrefs.SetInt(preferenceKey, preference);
                var shell = shellObject.AddComponent<EditorShellBootstrap>();
                shell.enabled = false;
                var canvas = new MapCanvasElement();
                var controls = new VisualElement();
                var viewButton = new Button();
                controls.Add(viewButton);
                var toggle = new Toggle();
                var shellType = typeof(EditorShellBootstrap);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                shellType.GetField("mapCanvas", flags).SetValue(shell, canvas);
                shellType.GetField("view3DButton", flags).SetValue(shell, viewButton);
                shellType.GetField("freeLookCameraToggle", flags).SetValue(shell, toggle);

                shellType.GetMethod("CreateCameraModeButton", flags).Invoke(shell, null);

                var button = (Button)shellType.GetField("cameraModeButton", flags).GetValue(shell);
                Assert.AreEqual(expectedFreeLook, canvas.FreeLookCamera);
                Assert.AreEqual(expectedFreeLook, toggle.value);
                Assert.AreEqual(expectedFreeLook, button.ClassListContains("view-control-active"));
                Assert.AreEqual(controls.IndexOf(viewButton) + 1, controls.IndexOf(button));
                Assert.AreEqual(DisplayStyle.None, button.style.display.value);

                canvas.EnterOrbitView();
                shellType.GetMethod("RefreshCameraModeControls", flags).Invoke(shell, null);
                Assert.AreEqual(DisplayStyle.Flex, button.style.display.value);
                foreach (var freeLook in new[] { false, true })
                {
                    shellType.GetMethod("SetFreeLookCamera", flags).Invoke(shell, new object[] { freeLook });
                    Assert.AreEqual(freeLook, canvas.FreeLookCamera);
                    Assert.AreEqual(freeLook, toggle.value);
                    Assert.AreEqual(freeLook, button.ClassListContains("view-control-active"));
                    Assert.AreEqual(freeLook ? 1 : 0, PlayerPrefs.GetInt(preferenceKey, -1));
                }

                canvas.LeaveOrbitView();
                shellType.GetMethod("RefreshCameraModeControls", flags).Invoke(shell, null);
                Assert.AreEqual(DisplayStyle.None, button.style.display.value);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(shellObject);
                if (hadPreference)
                    PlayerPrefs.SetInt(preferenceKey, previousPreference);
                else
                    PlayerPrefs.DeleteKey(preferenceKey);
                PlayerPrefs.Save();
            }
        }

        private static MapOrbitCamera OrbitCameraOf(MapCanvasElement canvas)
        {
            return (MapOrbitCamera)typeof(MapCanvasElement).GetMethod("OrbitCamera",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(canvas, null);
        }

        private static void MovePointer(MapCanvasElement canvas, Vector2 position)
        {
            using (var move = PointerMoveEvent.GetPooled(new Event
            {
                type = EventType.MouseDrag, button = 1, mousePosition = position
            }))
                InvokePointerHandler(canvas, "OnPointerMove", move);
        }

        private static void InvokePointerHandler(MapCanvasElement canvas, string name, EventBase evt)
        {
            typeof(MapCanvasElement).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(canvas, new object[] { evt });
        }

        [Test]
        public void OrbitMovementPassesThroughTerrainAndKeepsItsHeightWhenTerrainChanges()
        {
            var terrainHeight = 100f;
            var canvas = new MapCanvasElement { GroundHeight = _ => terrainHeight };
            canvas.EnterOrbitView();
            Assert.AreEqual(100f, canvas.OrbitHeight);
            var start = canvas.OrbitTarget;
            var stamp = canvas.CameraStamp;

            canvas.MoveOrbitTarget(new Vector3(0f, -150f, 0f));
            Assert.AreEqual(-50f, canvas.OrbitHeight);
            Assert.AreNotEqual(stamp, canvas.CameraStamp);
            canvas.MoveOrbitTarget(new Vector3(12f, 0f, -8f));
            Assert.AreEqual(start + new Vector2(12f, -8f), canvas.OrbitTarget);
            terrainHeight = 500f;
            canvas.SetOrbit(0f, 0f, 30f);

            var camera = (MapOrbitCamera)typeof(MapCanvasElement).GetMethod("OrbitCamera",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(canvas, null);
            Assert.AreEqual(new Vector3(start.x + 12f, -50f, start.y - 38f), camera.Position);

            canvas.MoveOrbitTarget(new Vector3(0f, 10000f, 0f));
            Assert.AreEqual(9950f, canvas.OrbitHeight);
        }

        [Test]
        public void OrbitEntryWithoutTerrainStartsAtZeroHeight()
        {
            var canvas = new MapCanvasElement();
            canvas.EnterOrbitView();
            Assert.AreEqual(0f, canvas.OrbitHeight);
        }

        [Test]
        public void OrbitJumpsResetHeightToTerrainAtTheNewTarget()
        {
            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            var canvas = new MapCanvasElement { GroundHeight = point => point.x + point.y };
            canvas.SetMap(summary, false);
            canvas.EnterOrbitView();
            canvas.MoveOrbitTarget(new Vector3(0f, -1000f, 0f));
            canvas.CenterOn(summary.Tiles[0], null);
            Assert.AreEqual(canvas.OrbitTarget.x + canvas.OrbitTarget.y, canvas.OrbitHeight);

            canvas.MoveOrbitTarget(new Vector3(0f, -1000f, 0f));
            canvas.FitToMap();
            Assert.AreEqual(canvas.OrbitTarget.x + canvas.OrbitTarget.y, canvas.OrbitHeight);

            canvas.MoveOrbitTarget(new Vector3(0f, -1000f, 0f));
            canvas.ShowWorldBox(new OmsiMapPoint(20, 30), new OmsiMapPoint(40, 50), Vector4.zero);
            Assert.AreEqual(canvas.OrbitTarget.x + canvas.OrbitTarget.y, canvas.OrbitHeight);
        }

        private void WriteTile(string relative, params string[] lines)
        {
            var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(string.Join("\r\n", lines) + "\r\n")).ToArray();
            File.WriteAllBytes(Path.Combine(mapFolder, relative), bytes);
        }
    }
}
