using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using OmsiMapEditor.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace OmsiMapEditor.Tests
{
    public sealed class EditorKeybindIntegrationTests
    {
        public sealed class KeybindTestWindow : EditorWindow
        {
        }

        private KeybindTestWindow routingWindow;
        private GameObject shellObject;
        private EditorShellBootstrap shell;
        private MapCanvasElement canvas;
        private VisualElement root;
        private Dictionary<string, int> preferences;
        private HashSet<KeyCode> held;
        private EditorKeybinds bindings;
        private int saves;

        [SetUp]
        public void SetUp()
        {
            shellObject = new GameObject("Keybind integration test");
            // Awake builds the application UI; keep this fixture inactive throughout the test.
            shellObject.SetActive(false);
            shell = shellObject.AddComponent<EditorShellBootstrap>();
            shell.enabled = false;
            preferences = new Dictionary<string, int>();
            held = new HashSet<KeyCode>();
            saves = 0;
            bindings = CreateBindings();
            root = new VisualElement();
            canvas = new MapCanvasElement();
            root.Add(canvas);
            SetField("rootElement", root);
            SetField("mapCanvas", canvas);
            SetField("editorKeybinds", bindings);
        }

        [TearDown]
        public void TearDown()
        {
            root?.RemoveFromHierarchy();
            if (routingWindow != null)
            {
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                    LogAssert.Expect(LogType.Error, "No graphic device is available to initialize the view.");
                routingWindow.Close();
                routingWindow = null;
            }
            Object.DestroyImmediate(shellObject);
        }

        [TestCase((int)EditorKeybindAction.CameraForward)]
        [TestCase((int)EditorKeybindAction.CameraFast)]
        public void CameraBindingIn3DPreventsRepeatedMoveFromTogglingAxes(int cameraAction)
        {
            bindings.SetKey((EditorKeybindAction)cameraAction, KeyCode.F6);
            bindings.SetKey(EditorKeybindAction.ToolMove, KeyCode.F6);
            SetField("activeTool", EditorTool.Move);
            canvas.Tool = EditorTool.Move;
            canvas.LocalArrowAxes = false;
            canvas.EnterOrbitView();

            using (var evt = KeyDown(KeyCode.F6))
            {
                Invoke("OnShortcut", evt);

                Assert.IsTrue(evt.isPropagationStopped, "The camera must consume the shared key before tool handling.");
                Assert.IsFalse(canvas.LocalArrowAxes);
                Assert.AreEqual(EditorTool.Move, GetField<EditorTool>("activeTool"));
                Assert.AreEqual(EditorTool.Move, canvas.Tool);
            }
        }

        [TestCase(KeyCode.F6)]
        [TestCase(KeyCode.Delete)]
        [TestCase(KeyCode.R)]
        [TestCase(KeyCode.Y)]
        public void RepeatedCustomMoveKeyIn2DTogglesAxesInBothDirections(KeyCode key)
        {
            bindings.SetKey(EditorKeybindAction.ToolMove, key);
            SetField("activeTool", EditorTool.Move);
            canvas.Tool = EditorTool.Move;
            canvas.LocalArrowAxes = false;

            using (var evt = KeyDown(key))
            {
                Invoke("OnShortcut", evt);
                Assert.IsTrue(evt.isPropagationStopped);
                Assert.IsTrue(canvas.LocalArrowAxes);
            }
            using (var evt = KeyDown(key))
            {
                Invoke("OnShortcut", evt);
                Assert.IsTrue(evt.isPropagationStopped);
                Assert.IsFalse(canvas.LocalArrowAxes);
            }
            Assert.AreEqual(EditorTool.Move, GetField<EditorTool>("activeTool"));
        }

        [TestCase(EventModifiers.Control)]
        [TestCase(EventModifiers.Command)]
        [TestCase(EventModifiers.Alt)]
        public void CameraBindingDoesNotConsumeModifiedShortcut(EventModifiers modifiers)
        {
            bindings.SetKey(EditorKeybindAction.CameraForward, KeyCode.F6);
            canvas.EnterOrbitView();

            using (var evt = KeyDown(KeyCode.F6, modifiers))
            {
                Invoke("OnShortcut", evt);
                Assert.IsFalse(evt.isPropagationStopped);
            }
        }

        [Test]
        public void EscapeCancelsCaptureWithoutClosingSettingsOrChangingBinding()
        {
            var dialog = BeginCapture(EditorKeybindAction.CameraForward);

            using (var evt = KeyDown(KeyCode.Escape))
            {
                Assert.IsTrue((bool)Invoke("TryCaptureKeybind", evt));
                Assert.IsTrue(evt.isImmediatePropagationStopped);
            }
            Assert.IsNull(GetField<EditorKeybindAction?>("capturingKeybind"));
            Assert.IsTrue(dialog.IsShown);
            Assert.AreEqual(KeyCode.W, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(0, saves);
            Assert.IsEmpty(preferences);
        }

        [TestCase(KeyCode.LeftControl)]
        [TestCase(KeyCode.RightControl)]
        [TestCase(KeyCode.LeftAlt)]
        [TestCase(KeyCode.RightAlt)]
        [TestCase(KeyCode.LeftCommand)]
        [TestCase(KeyCode.RightCommand)]
        public void ReservedModifierLeavesCaptureWaitingWithoutSaving(KeyCode key)
        {
            var dialog = BeginCapture(EditorKeybindAction.CameraForward);

            using (var evt = KeyDown(key))
            {
                Assert.IsTrue((bool)Invoke("TryCaptureKeybind", evt));
                Assert.IsTrue(evt.isImmediatePropagationStopped);
            }
            Assert.AreEqual(EditorKeybindAction.CameraForward, GetField<EditorKeybindAction?>("capturingKeybind"));
            Assert.IsTrue(dialog.IsShown);
            Assert.AreEqual(KeyCode.W, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(0, saves);
            Assert.IsEmpty(preferences);
        }

        [Test]
        public void ValidCapturePersistsBindingAndEndsCaptureWithoutClosingSettings()
        {
            var dialog = BeginCapture(EditorKeybindAction.CameraForward);

            using (var evt = KeyDown(KeyCode.F6))
            {
                Assert.IsTrue((bool)Invoke("TryCaptureKeybind", evt));
                Assert.IsTrue(evt.isImmediatePropagationStopped);
            }
            Assert.IsNull(GetField<EditorKeybindAction?>("capturingKeybind"));
            Assert.IsTrue(dialog.IsShown);
            Assert.AreEqual(1, saves);
            Assert.AreEqual(KeyCode.F6, CreateBindings().GetKey(EditorKeybindAction.CameraForward));
            using (var evt = KeyDown(KeyCode.F7))
            {
                Assert.IsFalse((bool)Invoke("TryCaptureKeybind", evt));
                Assert.IsFalse(evt.isPropagationStopped);
            }
            Assert.AreEqual(KeyCode.F6, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(1, saves);
        }

        [TestCase(KeyCode.Space)]
        [TestCase(KeyCode.Return)]
        [TestCase(KeyCode.UpArrow)]
        public void CameraKeyStopsBeforeFocusedButtonHandler(KeyCode key)
        {
            var button = RoutingButton();
            bindings.SetKey(EditorKeybindAction.CameraFast, key);
            canvas.EnterOrbitView();
            var received = 0;
            root.RegisterCallback((EventCallback<KeyDownEvent>)System.Delegate.CreateDelegate(
                typeof(EventCallback<KeyDownEvent>), shell,
                typeof(EditorShellBootstrap).GetMethod("OnShortcut", BindingFlags.Instance | BindingFlags.NonPublic)),
                TrickleDown.TrickleDown);
            button.RegisterCallback<KeyDownEvent>(_ => received++);

            using (var evt = KeyDown(key))
            {
                evt.target = button;
                root.SendEvent(evt);
                Assert.IsTrue(evt.isPropagationStopped);
            }
            Assert.AreEqual(0, received, "The focused menu/button must not act on a camera key.");
        }

        [TestCase(KeyCode.Space)]
        [TestCase(KeyCode.Return)]
        [TestCase(KeyCode.UpArrow)]
        public void CameraNavigationIsBlockedAfterKeyDownAndWhileKeyRemainsHeld(KeyCode key)
        {
            bindings.SetKey(EditorKeybindAction.CameraFast, key);
            canvas.EnterOrbitView();
            using (var evt = KeyDown(key))
                Invoke("OnShortcut", evt);
            using (var evt = CameraNavigation(key))
            {
                Invoke("GuardKeybindNavigation", evt);
                Assert.IsTrue(evt.isImmediatePropagationStopped);
            }

            SetField("cameraNavigationKeyFrame", -10);
            held.Add(key);
            using (var evt = CameraNavigation(key))
            {
                Invoke("GuardKeybindNavigation", evt);
                Assert.IsTrue(evt.isImmediatePropagationStopped, "Held keys must suppress navigation repeats after the frame guard expires.");
            }
            held.Clear();
            using (var evt = CameraNavigation(key))
            {
                Invoke("GuardKeybindNavigation", evt);
                Assert.IsFalse(evt.isPropagationStopped, "Navigation must resume when the camera key is released.");
            }
        }

        [TestCase(KeyCode.Space)]
        [TestCase(KeyCode.UpArrow)]
        public void CameraNavigationGuardStopsRoutingToFocusedButton(KeyCode key)
        {
            var button = RoutingButton();
            var received = 0;
            root.RegisterCallback<NavigationSubmitEvent>(evt => Invoke("GuardKeybindNavigation", evt), TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationMoveEvent>(evt => Invoke("GuardKeybindNavigation", evt), TrickleDown.TrickleDown);
            button.RegisterCallback<NavigationSubmitEvent>(_ => received++);
            button.RegisterCallback<NavigationMoveEvent>(_ => received++);
            bindings.SetKey(EditorKeybindAction.CameraFast, key);
            canvas.EnterOrbitView();
            SetField("cameraNavigationKeyFrame", -10);

            using (var evt = CameraNavigation(key))
            {
                evt.target = button;
                root.SendEvent(evt);
            }
            Assert.AreEqual(1, received, "Released camera keys must allow navigation to reach the button.");
            held.Add(key);
            using (var evt = CameraNavigation(key))
            {
                evt.target = button;
                root.SendEvent(evt);
                Assert.IsTrue(evt.isImmediatePropagationStopped);
            }
            Assert.AreEqual(1, received);
        }

        [UnityTest]
        public IEnumerator CaptureStopsDialogKeysAndFollowupSubmitWithoutClosingSettings()
        {
            RoutingButton().RemoveFromHierarchy();
            root.RegisterCallback<KeyDownEvent>(evt =>
            {
                Assert.IsTrue((bool)Invoke("TryCaptureKeybind", evt), "The root must capture the dialog key before its target handles it.");
            }, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationSubmitEvent>(evt => Invoke("GuardKeybindNavigation", evt), TrickleDown.TrickleDown);
            foreach (var key in new[] { KeyCode.Escape, KeyCode.Space, KeyCode.Return })
            {
                var previousKey = bindings.GetKey(EditorKeybindAction.CameraForward);
                var previousSaves = saves;
                var dialog = BeginCapture(EditorKeybindAction.CameraForward);
                // An attached dialog needs a panel update before resolved display reflects Show().
                yield return null;
                Assert.IsTrue(dialog.IsShown, "The attached settings dialog must be shown before capturing " + key);
                var buttonActions = 0;
                var targetEvents = 0;
                dialog.Primary.clicked += () => buttonActions++;
                dialog.Primary.RegisterCallback<KeyDownEvent>(_ => targetEvents++);
                dialog.Primary.RegisterCallback<NavigationSubmitEvent>(_ => targetEvents++);

                using (var evt = KeyDown(key))
                {
                    evt.target = dialog.Primary;
                    root.SendEvent(evt);
                    Assert.IsTrue(evt.isImmediatePropagationStopped, "Capture must stop " + key + " before dialog handling.");
                }
                using (var evt = NavigationSubmitEvent.GetPooled())
                {
                    evt.target = dialog.Primary;
                    root.SendEvent(evt);
                    Assert.IsTrue(evt.isImmediatePropagationStopped, "Capture must stop followup submit after " + key);
                }
                Assert.IsTrue(dialog.IsShown, "Capturing " + key + " must leave settings open.");
                Assert.IsNull(GetField<EditorKeybindAction?>("capturingKeybind"));
                Assert.AreEqual(0, targetEvents, "The dialog button must not receive captured " + key);
                Assert.AreEqual(0, buttonActions, "The dialog button must not activate for captured " + key);
                Assert.AreEqual(key == KeyCode.Escape ? previousKey : key, bindings.GetKey(EditorKeybindAction.CameraForward));
                Assert.AreEqual(previousSaves + (key == KeyCode.Escape ? 0 : 1), saves);
                dialog.Hide();
                dialog.Overlay.RemoveFromHierarchy();
            }
        }

        private Button RoutingButton()
        {
            routingWindow = ScriptableObject.CreateInstance<KeybindTestWindow>();
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                LogAssert.Expect(LogType.Error, "No graphic device is available to initialize the view.");
                LogAssert.Expect(LogType.Error, "No graphic device is available to show the window.");
                LogAssert.Expect(LogType.Error, "No graphic device is available to initialize the view.");
            }
            routingWindow.Show();
            routingWindow.rootVisualElement.Add(root);
            Assert.IsNotNull(root.panel, "Routing tests require an attached EditorWindow panel.");
            var button = new Button();
            root.Add(button);
            var reachedRoot = false;
            EventCallback<KeyDownEvent> probe = _ => reachedRoot = true;
            root.RegisterCallback(probe, TrickleDown.TrickleDown);
            using (var evt = KeyDown(KeyCode.F12))
            {
                evt.target = button;
                root.SendEvent(evt);
            }
            root.UnregisterCallback(probe, TrickleDown.TrickleDown);
            Assert.IsTrue(reachedRoot, "The attached panel must route the button key through the root.");
            return button;
        }

        private static EventBase CameraNavigation(KeyCode key)
        {
            if (key == KeyCode.UpArrow)
                return NavigationMoveEvent.GetPooled(NavigationMoveEvent.Direction.Up);
            return NavigationSubmitEvent.GetPooled();
        }

        private ModalDialog BeginCapture(EditorKeybindAction action)
        {
            var dialog = ModalDialog.Create(new DialogOptions
            {
                Name = "test-keybind-settings",
                TitleKey = "settings.title",
                Buttons = new[] { new DialogButton { TextKey = "settings.close", Role = DialogButtonRole.Primary } }
            });
            root.Add(dialog.Overlay);
            dialog.Show();
            SetField("settingsDialog", dialog);
            SetField("capturingKeybind", action);
            return dialog;
        }

        private EditorKeybinds CreateBindings()
        {
            return new EditorKeybinds(
                (key, fallback) => preferences.TryGetValue(key, out var value) ? value : fallback,
                (key, value) => preferences[key] = value,
                key => preferences.Remove(key),
                () => saves++,
                key => held.Contains(key));
        }

        private static KeyDownEvent KeyDown(KeyCode key, EventModifiers modifiers = EventModifiers.None)
        {
            return KeyDownEvent.GetPooled(new Event
            {
                type = EventType.KeyDown,
                keyCode = key,
                modifiers = modifiers
            });
        }

        private void SetField(string name, object value)
        {
            typeof(EditorShellBootstrap).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(shell, value);
        }

        private T GetField<T>(string name)
        {
            return (T)typeof(EditorShellBootstrap).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(shell);
        }

        private object Invoke(string name, EventBase evt)
        {
            return typeof(EditorShellBootstrap).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(shell, new object[] { evt });
        }
    }
}
