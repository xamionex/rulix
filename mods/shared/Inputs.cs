using System;
using System.Collections.Generic;
using System.Linq;

namespace Rulix
{
    /// <summary>Keys and controller buttons by the names that rules use.</summary>
    internal static class Inputs
    {
        private const float TriggerPoint = 0.3f;

        private sealed class PadButton
        {
            public readonly string Name;
            /// <summary>The number that the games and many mods save for this button.</summary>
            public readonly int Code;
            public readonly Func<GamePadState, bool> Down;

            public PadButton(string name, int code, Func<GamePadState, bool> down)
            {
                Name = name;
                Code = code;
                Down = down;
            }
        }

        private static readonly PadButton[] PadButtons =
        {
            new PadButton("A", InputMapping.KEY_GAMEPAD_BUTTON_A, p => p.Buttons.A == ButtonState.Pressed),
            new PadButton("B", InputMapping.KEY_GAMEPAD_BUTTON_B, p => p.Buttons.B == ButtonState.Pressed),
            new PadButton("X", InputMapping.KEY_GAMEPAD_BUTTON_X, p => p.Buttons.X == ButtonState.Pressed),
            new PadButton("Y", InputMapping.KEY_GAMEPAD_BUTTON_Y, p => p.Buttons.Y == ButtonState.Pressed),
            new PadButton("LB", InputMapping.KEY_GAMEPAD_BUTTON_L1, p => p.Buttons.LeftShoulder == ButtonState.Pressed),
            new PadButton("RB", InputMapping.KEY_GAMEPAD_BUTTON_R1, p => p.Buttons.RightShoulder == ButtonState.Pressed),
            new PadButton("LT", InputMapping.KEY_GAMEPAD_BUTTON_L2, p => p.Triggers.Left > TriggerPoint),
            new PadButton("RT", InputMapping.KEY_GAMEPAD_BUTTON_R2, p => p.Triggers.Right > TriggerPoint),
            new PadButton("L3", InputMapping.KEY_GAMEPAD_BUTTON_L3, p => p.Buttons.LeftStick == ButtonState.Pressed),
            new PadButton("R3", InputMapping.KEY_GAMEPAD_BUTTON_R3, p => p.Buttons.RightStick == ButtonState.Pressed),
            new PadButton("Start", InputMapping.KEY_GAMEPAD_BUTTON_START, p => p.Buttons.Start == ButtonState.Pressed),
            new PadButton("Back", InputMapping.KEY_GAMEPAD_BUTTON_SELECT, p => p.Buttons.Back == ButtonState.Pressed),
            new PadButton("Left", InputMapping.KEY_GAMEPAD_DPAD_LEFT, p => p.DPad.Left == ButtonState.Pressed),
            new PadButton("Right", InputMapping.KEY_GAMEPAD_DPAD_RIGHT, p => p.DPad.Right == ButtonState.Pressed),
            new PadButton("Up", InputMapping.KEY_GAMEPAD_DPAD_UP, p => p.DPad.Up == ButtonState.Pressed),
            new PadButton("Down", InputMapping.KEY_GAMEPAD_DPAD_DOWN, p => p.DPad.Down == ButtonState.Pressed),
        };

        private static readonly Dictionary<string, Keys[]> KeysByName = AllKeys();

        private static Dictionary<string, Keys[]> AllKeys()
        {
            var keys = new Dictionary<string, Keys[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "Shift", new[] { Keys.LeftShift, Keys.RightShift } },
                { "Ctrl", new[] { Keys.LeftControl, Keys.RightControl } },
                { "Alt", new[] { Keys.LeftAlt, Keys.RightAlt } },
            };
            foreach (var name in Enum.GetNames(typeof(Keys))) keys[name] = new[] { (Keys)Enum.Parse(typeof(Keys), name) };
            // The game calls the number keys D0 to D9.
            for (int i = 0; i <= 9; i++) keys[i.ToString()] = keys["D" + i];
            return keys;
        }

        public static bool IsKey(string name) { return KeysByName.ContainsKey(name); }

        public static bool KeyDown(string name)
        {
            if (!KeysByName.TryGetValue(name, out var keys)) throw new RuleException("there is no key called '" + name + "'");
            return Api.HasFocus && keys.Any(k => Keyboard.GetState().IsKeyDown(k));
        }

        public static bool ButtonDown(string name)
        {
            var button = PadButtons.FirstOrDefault(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (button == null) throw new RuleException("there is no controller button called '" + name + "'");
            return Api.HasFocus && button.Down(Api.Pad);
        }

        /// <summary>The name behind a saved number, or null for the sticks, the mouse and everything else that rules can't use.</summary>
        public static string ButtonName(int code) { return PadButtons.FirstOrDefault(b => b.Code == code)?.Name; }
    }
}
