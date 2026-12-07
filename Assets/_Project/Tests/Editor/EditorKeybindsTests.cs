using System;
using System.Collections.Generic;
using NUnit.Framework;
using OmsiMapEditor.UI;
using UnityEngine;

namespace OmsiMapEditor.Tests
{
    public sealed class EditorKeybindsTests
    {
        private Dictionary<string, int> preferences;
        private HashSet<KeyCode> held;
        private int saves;
        private EditorKeybinds bindings;

        [SetUp]
        public void SetUp()
        {
            preferences = new Dictionary<string, int>();
            held = new HashSet<KeyCode>();
            saves = 0;
            bindings = CreateBindings();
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

        [Test]
        public void DefaultsRecognizeCameraMovementAndEveryTool()
        {
            Assert.AreEqual(KeyCode.W, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(KeyCode.S, bindings.GetKey(EditorKeybindAction.CameraBackward));
            Assert.AreEqual(KeyCode.A, bindings.GetKey(EditorKeybindAction.CameraLeft));
            Assert.AreEqual(KeyCode.D, bindings.GetKey(EditorKeybindAction.CameraRight));
            Assert.AreEqual(KeyCode.LeftShift, bindings.GetKey(EditorKeybindAction.CameraFast));
            var keys = new[] { KeyCode.Q, KeyCode.W, KeyCode.E, KeyCode.R, KeyCode.T, KeyCode.G,
                KeyCode.M, KeyCode.V, KeyCode.L, KeyCode.A, KeyCode.B };
            for (var index = 0; index < keys.Length; index++)
            {
                var tool = (EditorTool)index;
                Assert.AreEqual(keys[index], bindings.GetToolKey(tool));
                Assert.AreEqual(keys[index], bindings.GetKey(EditorKeybinds.ToolAction(tool)));
                Assert.IsTrue(bindings.TryGetToolOfKey(keys[index], out var found));
                Assert.AreEqual(tool, found);
            }
            Assert.IsTrue(bindings.IsCameraMovementKey(KeyCode.W));
            Assert.IsTrue(bindings.IsCameraMovementKey(KeyCode.LeftShift));
            Assert.IsTrue(bindings.IsCameraMovementKey(KeyCode.RightShift));
            Assert.AreEqual(0, saves);
        }

        [TestCase(KeyCode.LeftShift, KeyCode.LeftShift)]
        [TestCase(KeyCode.LeftShift, KeyCode.RightShift)]
        [TestCase(KeyCode.RightShift, KeyCode.LeftShift)]
        [TestCase(KeyCode.RightShift, KeyCode.RightShift)]
        public void ShiftFastBindingAcceptsEitherShift(KeyCode binding, KeyCode pressed)
        {
            bindings.SetKey(EditorKeybindAction.CameraFast, binding);
            held.Add(pressed);
            Assert.IsTrue(bindings.IsCameraFastHeld());
            Assert.IsTrue(bindings.IsHeld(EditorKeybindAction.CameraFast));
        }

        [Test]
        public void CustomFastBindingUsesOnlyItsAssignedKey()
        {
            bindings.SetKey(EditorKeybindAction.CameraFast, KeyCode.Space);
            Assert.IsTrue(bindings.IsCameraMovementKey(KeyCode.Space));
            Assert.IsFalse(bindings.IsCameraMovementKey(KeyCode.LeftShift));
            Assert.IsFalse(bindings.IsCameraMovementKey(KeyCode.RightShift));
            held.Add(KeyCode.LeftShift);
            held.Add(KeyCode.RightShift);
            Assert.IsFalse(bindings.IsCameraFastHeld());
            held.Add(KeyCode.Space);
            Assert.IsTrue(bindings.IsCameraFastHeld());
        }

        [Test]
        public void RebindingMovementUpdatesMatchingAndHeldState()
        {
            bindings.SetKey(EditorKeybindAction.CameraForward, KeyCode.UpArrow);
            held.Add(KeyCode.W);
            Assert.IsFalse(bindings.IsHeld(EditorKeybindAction.CameraForward));
            Assert.IsFalse(bindings.IsCameraMovementKey(KeyCode.W));
            held.Add(KeyCode.UpArrow);
            Assert.IsTrue(bindings.IsHeld(EditorKeybindAction.CameraForward));
            Assert.IsTrue(bindings.IsCameraMovementKey(KeyCode.UpArrow));
        }

        [Test]
        public void CameraKeyHeldChecksOnlyTheBoundPhysicalKey()
        {
            bindings.SetKey(EditorKeybindAction.CameraForward, KeyCode.UpArrow);
            Assert.IsFalse(bindings.IsCameraKeyHeld(KeyCode.UpArrow));
            held.Add(KeyCode.UpArrow);
            held.Add(KeyCode.Space);
            held.Add(KeyCode.W);
            Assert.IsTrue(bindings.IsCameraKeyHeld(KeyCode.UpArrow));
            Assert.IsFalse(bindings.IsCameraKeyHeld(KeyCode.Space));
            Assert.IsFalse(bindings.IsCameraKeyHeld(KeyCode.W));
        }

        [TestCase(KeyCode.LeftShift)]
        [TestCase(KeyCode.RightShift)]
        public void CameraKeyHeldAcceptsEitherFastShiftIndividually(KeyCode pressed)
        {
            held.Add(pressed);
            Assert.IsTrue(bindings.IsCameraKeyHeld(pressed));
            var other = pressed == KeyCode.LeftShift ? KeyCode.RightShift : KeyCode.LeftShift;
            Assert.IsFalse(bindings.IsCameraKeyHeld(other));
        }

        [Test]
        public void CameraKeyHeldDoesNotPollInputForNone()
        {
            var queried = false;
            bindings = new EditorKeybinds((key, fallback) => fallback, (key, value) => { },
                key => { }, () => { }, key => { queried = true; return true; });
            Assert.IsFalse(bindings.IsCameraKeyHeld(KeyCode.None));
            Assert.IsFalse(queried);
        }

        [Test]
        public void ToolConflictClearsPreviousBindingAndPersistsAcrossReload()
        {
            bindings.SetKey(EditorKeybindAction.ToolDrag, KeyCode.W);
            Assert.AreEqual(1, saves);
            bindings = CreateBindings();
            Assert.AreEqual(KeyCode.W, bindings.GetToolKey(EditorTool.Drag));
            Assert.AreEqual(KeyCode.None, bindings.GetToolKey(EditorTool.Move));
            Assert.IsTrue(bindings.TryGetToolOfKey(KeyCode.W, out var tool));
            Assert.AreEqual(EditorTool.Drag, tool);
        }

        [Test]
        public void CameraConflictClearsPreviousBindingAndPersistsAcrossReload()
        {
            bindings.SetKey(EditorKeybindAction.CameraLeft, KeyCode.W);
            bindings = CreateBindings();
            Assert.AreEqual(KeyCode.W, bindings.GetKey(EditorKeybindAction.CameraLeft));
            Assert.AreEqual(KeyCode.None, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(KeyCode.W, bindings.GetToolKey(EditorTool.Move));
        }

        [TestCase(KeyCode.LeftShift)]
        [TestCase(KeyCode.RightShift)]
        public void MovementShiftAssignmentClearsFastBinding(KeyCode key)
        {
            bindings.SetKey(EditorKeybindAction.CameraForward, key);
            Assert.AreEqual(KeyCode.None, bindings.GetKey(EditorKeybindAction.CameraFast));
            bindings = CreateBindings();
            Assert.AreEqual(KeyCode.None, bindings.GetKey(EditorKeybindAction.CameraFast));
        }

        [TestCase(KeyCode.LeftShift, KeyCode.RightShift)]
        [TestCase(KeyCode.RightShift, KeyCode.LeftShift)]
        public void FastShiftAssignmentClearsMovementOnEitherShift(KeyCode movement, KeyCode fast)
        {
            bindings.SetKey(EditorKeybindAction.CameraFast, KeyCode.Space);
            bindings.SetKey(EditorKeybindAction.CameraForward, movement);
            bindings.SetKey(EditorKeybindAction.CameraFast, fast);
            Assert.AreEqual(KeyCode.None, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(fast, bindings.GetKey(EditorKeybindAction.CameraFast));
        }

        [Test]
        public void LoadingDuplicateBindingsKeepsTheLaterActionWithinItsScope()
        {
            preferences["Mapforge.Keybind.CameraForward"] = (int)KeyCode.A;
            preferences["Mapforge.Keybind.ToolDrag"] = (int)KeyCode.W;
            bindings = CreateBindings();
            Assert.AreEqual(KeyCode.None, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(KeyCode.A, bindings.GetKey(EditorKeybindAction.CameraLeft));
            Assert.AreEqual(KeyCode.None, bindings.GetToolKey(EditorTool.Drag));
            Assert.AreEqual(KeyCode.W, bindings.GetToolKey(EditorTool.Move));
            Assert.AreEqual(0, saves);
        }

        [Test]
        public void LoadingInvalidFallbackAndEitherShiftStillResolvesConflicts()
        {
            preferences["Mapforge.Keybind.CameraForward"] = int.MaxValue;
            preferences["Mapforge.Keybind.CameraBackward"] = (int)KeyCode.W;
            preferences["Mapforge.Keybind.CameraLeft"] = (int)KeyCode.RightShift;
            bindings = CreateBindings();
            Assert.AreEqual(KeyCode.None, bindings.GetKey(EditorKeybindAction.CameraForward));
            Assert.AreEqual(KeyCode.W, bindings.GetKey(EditorKeybindAction.CameraBackward));
            Assert.AreEqual(KeyCode.None, bindings.GetKey(EditorKeybindAction.CameraLeft));
            Assert.AreEqual(KeyCode.LeftShift, bindings.GetKey(EditorKeybindAction.CameraFast));
            Assert.AreEqual(KeyCode.W, bindings.GetToolKey(EditorTool.Move));
        }

        [Test]
        public void CameraAndToolScopesCanShareKeys()
        {
            bindings.SetKey(EditorKeybindAction.CameraFast, KeyCode.Q);
            Assert.AreEqual(KeyCode.Q, bindings.GetToolKey(EditorTool.Drag));
            bindings.SetKey(EditorKeybindAction.ToolRotate, KeyCode.S);
            Assert.AreEqual(KeyCode.S, bindings.GetKey(EditorKeybindAction.CameraBackward));
        }

        [Test]
        public void NoneNeverMatchesOrQueriesHeldInput()
        {
            bindings.SetKey(EditorKeybindAction.CameraForward, KeyCode.None);
            bindings.SetKey(EditorKeybindAction.CameraFast, KeyCode.None);
            bindings.SetKey(EditorKeybindAction.ToolDrag, KeyCode.None);
            held.Add(KeyCode.None);
            Assert.IsFalse(bindings.IsCameraMovementKey(KeyCode.None));
            Assert.IsFalse(bindings.TryGetToolOfKey(KeyCode.None, out _));
            Assert.IsFalse(bindings.IsHeld(EditorKeybindAction.CameraForward));
            Assert.IsFalse(bindings.IsCameraFastHeld());
            Assert.AreEqual(KeyCode.S, bindings.GetKey(EditorKeybindAction.CameraBackward));
        }

        [Test]
        public void ResetDeletesOverridesRestoresDefaultsAndSaves()
        {
            preferences["unrelated"] = 42;
            bindings.SetKey(EditorKeybindAction.ToolDrag, KeyCode.W);
            bindings.SetKey(EditorKeybindAction.CameraForward, KeyCode.UpArrow);
            bindings.ResetToDefaults();
            Assert.AreEqual(3, saves);
            Assert.AreEqual(1, preferences.Count);
            Assert.AreEqual(42, preferences["unrelated"]);
            bindings = CreateBindings();
            Assert.AreEqual(KeyCode.Q, bindings.GetToolKey(EditorTool.Drag));
            Assert.AreEqual(KeyCode.W, bindings.GetToolKey(EditorTool.Move));
            Assert.AreEqual(KeyCode.W, bindings.GetKey(EditorKeybindAction.CameraForward));
        }

        [TestCase(KeyCode.None, false)]
        [TestCase(KeyCode.Escape, false)]
        [TestCase(KeyCode.LeftControl, false)]
        [TestCase(KeyCode.RightControl, false)]
        [TestCase(KeyCode.LeftCommand, false)]
        [TestCase(KeyCode.RightCommand, false)]
        [TestCase(KeyCode.LeftAlt, false)]
        [TestCase(KeyCode.RightAlt, false)]
        [TestCase(KeyCode.Mouse0, false)]
        [TestCase(KeyCode.Mouse6, false)]
        [TestCase(KeyCode.LeftShift, true)]
        [TestCase(KeyCode.RightShift, true)]
        [TestCase(KeyCode.W, true)]
        [TestCase(KeyCode.Space, true)]
        [TestCase(KeyCode.F12, true)]
        public void CanBindKeyRejectsReservedKeys(KeyCode key, bool expected)
        {
            Assert.AreEqual(expected, EditorKeybinds.CanBindKey(key));
        }

        [TestCase(KeyCode.None, "—")]
        [TestCase(KeyCode.W, "W")]
        [TestCase(KeyCode.Alpha1, "1")]
        [TestCase(KeyCode.LeftShift, "Shift")]
        [TestCase(KeyCode.RightShift, "Shift")]
        [TestCase(KeyCode.LeftControl, "Left Ctrl")]
        [TestCase(KeyCode.RightControl, "Right Ctrl")]
        [TestCase(KeyCode.UpArrow, "Up")]
        [TestCase(KeyCode.Space, "Space")]
        public void FormatKeyProducesReadableShortcutLabels(KeyCode key, string expected)
        {
            Assert.AreEqual(expected, EditorKeybinds.FormatKey(key));
        }
    }
}
