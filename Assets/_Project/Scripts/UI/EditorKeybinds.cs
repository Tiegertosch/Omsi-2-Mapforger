using System;
using System.Collections.Generic;
using UnityEngine;

namespace OmsiMapEditor.UI
{
    internal enum EditorKeybindAction
    {
        CameraForward,
        CameraBackward,
        CameraLeft,
        CameraRight,
        CameraFast,
        ToolDrag,
        ToolMove,
        ToolRotate,
        ToolRoad,
        ToolRows,
        ToolTerrain,
        ToolMarkings,
        ToolPriorities,
        ToolLanes,
        ToolSignals,
        ToolLine
    }

    internal sealed class EditorKeybinds
    {
        private const string PreferencePrefix = "Mapforge.Keybind.";
        private static readonly EditorKeybindAction[] All = (EditorKeybindAction[])Enum.GetValues(typeof(EditorKeybindAction));
        private readonly Dictionary<EditorKeybindAction, KeyCode> keys = new Dictionary<EditorKeybindAction, KeyCode>();
        private readonly Action<string, int> set;
        private readonly Action<string> delete;
        private readonly Action save;
        private readonly Func<KeyCode, bool> held;

        public EditorKeybinds(Func<string, int, int> get = null, Action<string, int> set = null,
            Action<string> delete = null, Action save = null, Func<KeyCode, bool> held = null)
        {
            get = get ?? ((key, fallback) => PlayerPrefs.GetInt(key, fallback));
            this.set = set ?? ((key, value) => PlayerPrefs.SetInt(key, value));
            this.delete = delete ?? (key => PlayerPrefs.DeleteKey(key));
            this.save = save ?? (() => PlayerPrefs.Save());
            this.held = held ?? (key => Input.GetKey(key));
            foreach (var action in All)
            {
                var fallback = DefaultKey(action);
                var key = (KeyCode)get(PreferencePrefix + action, (int)fallback);
                keys[action] = Enum.IsDefined(typeof(KeyCode), key) ? key : fallback;
                // Later actions win when stored overrides or invalid-value fallbacks collide.
                foreach (var previous in All)
                {
                    if (previous == action)
                    {
                        break;
                    }
                    if (BindingsConflict(action, keys[action], previous, keys[previous]))
                    {
                        keys[previous] = KeyCode.None;
                    }
                }
            }
        }

        public KeyCode GetKey(EditorKeybindAction action)
        {
            return keys[action];
        }

        public KeyCode GetToolKey(EditorTool tool)
        {
            return GetKey(ToolAction(tool));
        }

        public static EditorKeybindAction ToolAction(EditorTool tool)
        {
            switch (tool)
            {
                case EditorTool.Drag: return EditorKeybindAction.ToolDrag;
                case EditorTool.Move: return EditorKeybindAction.ToolMove;
                case EditorTool.Rotate: return EditorKeybindAction.ToolRotate;
                case EditorTool.Road: return EditorKeybindAction.ToolRoad;
                case EditorTool.Rows: return EditorKeybindAction.ToolRows;
                case EditorTool.Terrain: return EditorKeybindAction.ToolTerrain;
                case EditorTool.Markings: return EditorKeybindAction.ToolMarkings;
                case EditorTool.Priorities: return EditorKeybindAction.ToolPriorities;
                case EditorTool.Lanes: return EditorKeybindAction.ToolLanes;
                case EditorTool.Signals: return EditorKeybindAction.ToolSignals;
                case EditorTool.Line: return EditorKeybindAction.ToolLine;
                default: throw new ArgumentOutOfRangeException(nameof(tool), tool, "Unknown editor tool.");
            }
        }

        public void SetKey(EditorKeybindAction action, KeyCode key)
        {
            if (!keys.ContainsKey(action))
            {
                throw new ArgumentOutOfRangeException(nameof(action));
            }
            if (!Enum.IsDefined(typeof(KeyCode), key))
            {
                throw new ArgumentOutOfRangeException(nameof(key));
            }
            foreach (var other in All)
            {
                if (BindingsConflict(action, key, other, keys[other]))
                {
                    keys[other] = KeyCode.None;
                    set(PreferencePrefix + other, (int)KeyCode.None);
                }
            }
            keys[action] = key;
            set(PreferencePrefix + action, (int)key);
            save();
        }

        public void ResetToDefaults()
        {
            foreach (var action in All)
            {
                keys[action] = DefaultKey(action);
                delete(PreferencePrefix + action);
            }
            save();
        }

        public bool IsCameraMovementKey(KeyCode key)
        {
            return key != KeyCode.None && (key == GetKey(EditorKeybindAction.CameraForward)
                || key == GetKey(EditorKeybindAction.CameraBackward)
                || key == GetKey(EditorKeybindAction.CameraLeft)
                || key == GetKey(EditorKeybindAction.CameraRight)
                || key == GetKey(EditorKeybindAction.CameraFast)
                || (IsShift(key) && IsShift(GetKey(EditorKeybindAction.CameraFast))));
        }

        public bool IsCameraKeyHeld(KeyCode key)
        {
            return IsCameraMovementKey(key) && held(key);
        }

        public bool TryGetToolOfKey(KeyCode key, out EditorTool tool)
        {
            if (key != KeyCode.None)
            {
                foreach (var candidate in EditorToolRules.All)
                {
                    if (GetToolKey(candidate) == key)
                    {
                        tool = candidate;
                        return true;
                    }
                }
            }
            tool = EditorTool.Drag;
            return false;
        }

        public bool IsHeld(EditorKeybindAction action)
        {
            var key = GetKey(action);
            if (key == KeyCode.None)
            {
                return false;
            }
            if (action == EditorKeybindAction.CameraFast && IsShift(key))
            {
                return held(KeyCode.LeftShift) || held(KeyCode.RightShift);
            }
            return held(key);
        }

        public bool IsCameraFastHeld()
        {
            return IsHeld(EditorKeybindAction.CameraFast);
        }

        public static bool CanBindKey(KeyCode key)
        {
            return key != KeyCode.None && key != KeyCode.Escape
                && key != KeyCode.LeftControl && key != KeyCode.RightControl
                && key != KeyCode.LeftCommand && key != KeyCode.RightCommand
                && key != KeyCode.LeftAlt && key != KeyCode.RightAlt
                && (key < KeyCode.Mouse0 || key > KeyCode.Mouse6);
        }

        public static string FormatKey(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.None: return "—";
                case KeyCode.LeftShift:
                case KeyCode.RightShift: return "Shift";
                case KeyCode.LeftControl: return "Left Ctrl";
                case KeyCode.RightControl: return "Right Ctrl";
                case KeyCode.LeftCommand: return "Left Cmd";
                case KeyCode.RightCommand: return "Right Cmd";
                case KeyCode.LeftAlt: return "Left Alt";
                case KeyCode.RightAlt: return "Right Alt";
                case KeyCode.UpArrow: return "Up";
                case KeyCode.DownArrow: return "Down";
                case KeyCode.LeftArrow: return "Left";
                case KeyCode.RightArrow: return "Right";
                default:
                    var name = key.ToString();
                    return name.StartsWith("Alpha", StringComparison.Ordinal) ? name.Substring(5) : name;
            }
        }

        private static bool BindingsConflict(EditorKeybindAction action, KeyCode key, EditorKeybindAction other, KeyCode otherKey)
        {
            return action != other && key != KeyCode.None && IsCameraAction(action) == IsCameraAction(other)
                && (key == otherKey || ((action == EditorKeybindAction.CameraFast || other == EditorKeybindAction.CameraFast)
                    && IsShift(key) && IsShift(otherKey)));
        }

        private static bool IsShift(KeyCode key)
        {
            return key == KeyCode.LeftShift || key == KeyCode.RightShift;
        }

        private static bool IsCameraAction(EditorKeybindAction action)
        {
            return action >= EditorKeybindAction.CameraForward && action <= EditorKeybindAction.CameraFast;
        }

        private static KeyCode DefaultKey(EditorKeybindAction action)
        {
            switch (action)
            {
                case EditorKeybindAction.CameraForward: return KeyCode.W;
                case EditorKeybindAction.CameraBackward: return KeyCode.S;
                case EditorKeybindAction.CameraLeft: return KeyCode.A;
                case EditorKeybindAction.CameraRight: return KeyCode.D;
                case EditorKeybindAction.CameraFast: return KeyCode.LeftShift;
                default:
                    foreach (var tool in EditorToolRules.All)
                    {
                        if (ToolAction(tool) == action)
                        {
                            return EditorToolRules.KeyOf(tool);
                        }
                    }
                    throw new ArgumentOutOfRangeException(nameof(action));
            }
        }
    }
}
