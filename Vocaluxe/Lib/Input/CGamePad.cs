#region license
// This file is part of Vocaluxe.
// 
// Vocaluxe is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Vocaluxe is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Vocaluxe. If not, see <http://www.gnu.org/licenses/>.
#endregion

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SDL;
using Vocaluxe.Base;
using VocaluxeLib;

namespace Vocaluxe.Lib.Input
{
    unsafe class CGamePad : CControllerFramework
    {
        private const int PollIntervalMs = 5;
        private const int ReconnectWaitMs = 1000;
        private const int ErrorBackoffMs = 2000;
        private const int ThreadJoinTimeoutMs = 2000;

        private const int InitialRepeatDelayMs = 400;
        private const int KeyRepeatDelayMs = 100;

        private const float StickPressThreshold = 0.8f;
        private const float StickReleaseThreshold = 0.6f;
        private const float TriggerPressThreshold = 0.8f;
        private const float TriggerReleaseThreshold = 0.6f;

        private const float RightStickDeadZone = 0.15f;
        private const float MouseSpeedPxPerSecond = 1500.0f;
        private const float MaxMouseStepSeconds = 0.1f;

        private const int ConnectRumblePulses = 3;
        private const int ConnectRumblePulseMs = 125;

        private readonly object _Sync = new object();

        private static volatile EGamepadType _ConnectedType = EGamepadType.Generic;

        private readonly List<SKeyEvent> _PendingKeys = new List<SKeyEvent>();
        private readonly Stopwatch _MouseTimer = new Stopwatch();
        private readonly CRepeatingInput[] _RepeatingInputs =
        {
            new CRepeatingInput(_CreateKeyEvent(Keys.Up, EGamepadButton.None), (s, was) => s.DPad.IsUp || _IsAxisPressed(s.ThumbSticks.Left.Y, was)),
            new CRepeatingInput(_CreateKeyEvent(Keys.Down, EGamepadButton.None), (s, was) => s.DPad.IsDown || _IsAxisPressed(-s.ThumbSticks.Left.Y, was)),
            new CRepeatingInput(_CreateKeyEvent(Keys.Left, EGamepadButton.None), (s, was) => s.DPad.IsLeft || _IsAxisPressed(-s.ThumbSticks.Left.X, was)),
            new CRepeatingInput(_CreateKeyEvent(Keys.Right, EGamepadButton.None), (s, was) => s.DPad.IsRight || _IsAxisPressed(s.ThumbSticks.Left.X, was)),
            new CRepeatingInput(_CreateKeyEvent(Keys.PageUp, EGamepadButton.LeftTrigger), (s, was) => _IsTriggerPressed(s.Triggers.Left, was)),
            new CRepeatingInput(_CreateKeyEvent(Keys.PageDown, EGamepadButton.RightTrigger), (s, was) => _IsTriggerPressed(s.Triggers.Right, was)),
            new CRepeatingInput(_CreateKeyEvent(Keys.Space, EGamepadButton.X), (s, was) => s.Buttons.X, () => COnScreenKeyboard.IsOpen)
        };

        private volatile int _GamePadIndex = -1;
        private volatile bool _Active;
        private int _LastConnectedIndex = -1;
        private SDL_Gamepad* _GamePad;
        private SGamePadState _OldState;
        private Thread _HandlerThread;
        private ManualResetEvent _EvTerminate;
        private CRumbleTimer _RumbleTimer;

        private float _MouseX;
        private float _MouseY;

        public static EGamepadType ConnectedType
        {
            get { return _ConnectedType; }
        }

        public override string GetName()
        {
            return "GamePad";
        }

        public override bool Init()
        {
            _StopThread();

            if (!base.Init())
            {
                return false;
            }

            lock (_Sync)
            {
                _RumbleTimer = new CRumbleTimer();
            }

            _GamePadIndex = -1;
            _LastConnectedIndex = -1;
            _ResetInputState();

            _MouseX = CSettings.RenderW / 2.0f;
            _MouseY = CSettings.RenderH / 2.0f;

            return true;
        }

        public override void Connect()
        {
            if (_Active)
            {
                return;
            }

            if (_HandlerThread != null)
            {
                if (_HandlerThread.IsAlive)
                {
                    Debug.WriteLine("CGamePad: Previous handler thread is still running, cannot connect.");
                    return;
                }

                _HandlerThread = null;
            }

            if (_EvTerminate == null)
            {
                _EvTerminate = new ManualResetEvent(false);
            }
            else
            {
                _EvTerminate.Reset();
            }

            var evTerminate = _EvTerminate;
            _Active = true;
            _HandlerThread = new Thread(() => _MainLoop(evTerminate))
            {
                Name = "GamePad",
                Priority = ThreadPriority.BelowNormal,
                IsBackground = true
            };
            _HandlerThread.Start();
        }

        public override void Disconnect()
        {
            _StopThread();
        }

        public override void Close()
        {
            _StopThread();
            base.Close();
        }

        public override bool IsConnected()
        {
            return _GamePadIndex != -1;
        }

        public override void SetRumble(float duration)
        {
            lock (_Sync)
            {
                if (_RumbleTimer != null)
                {
                    _RumbleTimer.Set(duration);
                }
            }
        }

        private void _StopThread()
        {
            _Active = false;

            if (_EvTerminate != null)
            {
                _EvTerminate.Set();
            }

            if (_HandlerThread != null)
            {
                if (!_HandlerThread.Join(ThreadJoinTimeoutMs))
                {
                    Debug.WriteLine("CGamePad: Handler thread did not terminate within timeout.");
                    return;
                }

                _HandlerThread = null;
            }

            if (_EvTerminate != null)
            {
                _EvTerminate.Dispose();
                _EvTerminate = null;
            }
        }

        private void _MainLoop(WaitHandle evTerminate)
        {
            try
            {
                while (_Active && !evTerminate.WaitOne(PollIntervalMs))
                {
                    if (!_EnsureConnected(evTerminate))
                    {
                        continue;
                    }

                    try
                    {
                        _ProcessCurrentGamePad();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("CGamePad: Exception in input loop: " + ex);
                        _HandleDisconnect(false);
                        evTerminate.WaitOne(ErrorBackoffMs);
                    }
                }
            }
            finally
            {
                _StopVibration(_GamePad);
                _CloseGamePad();
            }
        }

        private bool _EnsureConnected(WaitHandle evTerminate)
        {
            if (_GamePadIndex != -1)
            {
                return true;
            }

            if (_DoConnect(evTerminate))
            {
                return true;
            }

            evTerminate.WaitOne(ReconnectWaitMs);
            return false;
        }

        private bool _DoConnect(WaitHandle evTerminate)
        {
            var index = _FindConnectedPad();
            if (index == -1)
            {
                return false;
            }

            var gamePad = SDL3.SDL_OpenGamepad((SDL_JoystickID)index);
            if (gamePad == null)
            {
                return false;
            }

            _ResetInputState();
            _ConnectedType = _GetGamepadType(gamePad);
            _GamePad = gamePad;
            _GamePadIndex = index;

            var isNewPad = index != _LastConnectedIndex;
            _LastConnectedIndex = index;
            if (isNewPad)
            {
                _PlayConnectRumble(gamePad, evTerminate);
            }

            return true;
        }

        private static int _FindConnectedPad()
        {
            try
            {
                using (var gamePads = SDL3.SDL_GetGamepads())
                {
                    if (gamePads != null && gamePads.Count > 0)
                    {
                        return (int)gamePads[0];
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("CGamePad: Failed to query the connected pads: " + ex);
            }

            return -1;
        }

        private static EGamepadType _GetGamepadType(SDL_Gamepad* gamePad)
        {
            switch (SDL3.SDL_GetGamepadType(gamePad))
            {
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOX360:
                    return EGamepadType.Xbox360;
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOXONE:
                    return EGamepadType.Xbox;
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_PS3:
                    return EGamepadType.PlayStation3;
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_PS4:
                    return EGamepadType.PlayStation4;
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_PS5:
                    return EGamepadType.PlayStation5;
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_PRO:
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_LEFT:
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_RIGHT:
                case SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_PAIR:
                    return EGamepadType.Nintendo;
                default:
                    return EGamepadType.Generic;
            }
        }

        private static void _PlayConnectRumble(SDL_Gamepad* gamePad, WaitHandle evTerminate)
        {
            try
            {
                for (var i = 0; i < ConnectRumblePulses; i++)
                {
                    _SetVibration(gamePad, true);
                    if (evTerminate.WaitOne(ConnectRumblePulseMs))
                    {
                        break;
                    }

                    _SetVibration(gamePad, false);
                    if (evTerminate.WaitOne(ConnectRumblePulseMs))
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("CGamePad: Failed during connect rumble sequence: " + ex);
            }
            finally
            {
                _StopVibration(gamePad);
            }
        }

        private static void _SetVibration(SDL_Gamepad* gamePad, bool on)
        {
            SDL3.SDL_RumbleGamepad(gamePad, on ? ushort.MaxValue : (ushort)0, on ? ushort.MaxValue : (ushort)0, on ? 10000u : 0u);
        }

        private void _ProcessCurrentGamePad()
        {
            var gamePad = _GamePad;
            if (_GamePadIndex == -1 || gamePad == null)
            {
                return;
            }

            if (!SDL3.SDL_GamepadConnected(gamePad))
            {
                _HandleDisconnect(true);
                return;
            }

            _UpdateRumble(gamePad);
            _HandleInput(SGamePadState.Get(gamePad, _ConnectedType == EGamepadType.Nintendo));
        }

        private void _UpdateRumble(SDL_Gamepad* gamePad)
        {
            bool startRumble;
            bool stopRumble;

            lock (_Sync)
            {
                startRumble = _RumbleTimer != null && _RumbleTimer.ShouldStart;
                stopRumble = _RumbleTimer != null && _RumbleTimer.ShouldStop;
            }

            if (startRumble)
            {
                _SetVibration(gamePad, true);
            }
            else if (stopRumble)
            {
                _SetVibration(gamePad, false);
            }
        }

        private void _HandleDisconnect(bool padRemoved)
        {
            _StopVibration(_GamePad);
            _CloseGamePad();

            if (padRemoved)
            {
                _LastConnectedIndex = -1;
            }

            _ResetInputState();
        }

        private void _CloseGamePad()
        {
            var gamePad = _GamePad;
            _GamePadIndex = -1;
            _GamePad = null;
            if (gamePad != null)
            {
                SDL3.SDL_CloseGamepad(gamePad);
            }
        }

        private static void _StopVibration(SDL_Gamepad* gamePad)
        {
            if (gamePad == null)
            {
                return;
            }

            try
            {
                _SetVibration(gamePad, false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("CGamePad: Failed to stop vibration: " + ex);
            }
        }

        private void _ResetInputState()
        {
            _OldState = new SGamePadState();
            foreach (var input in _RepeatingInputs)
            {
                input.Reset();
            }

            _MouseTimer.Reset();
        }

        private void _HandleInput(SGamePadState state)
        {
            _PendingKeys.Clear();

            foreach (var input in _RepeatingInputs)
            {
                input.Update(state, _PendingKeys);
            }

            _AddIfNewlyPressed(state.Buttons.Start, _OldState.Buttons.Start, Keys.Space, EGamepadButton.Start);
            _AddIfNewlyPressed(state.Buttons.A, _OldState.Buttons.A, Keys.Enter, EGamepadButton.A);
            _AddIfNewlyPressed(state.Buttons.B, _OldState.Buttons.B, Keys.Escape, EGamepadButton.B);
            _AddIfNewlyPressed(state.Buttons.Y, _OldState.Buttons.Y, Keys.None, EGamepadButton.Y);
            _AddIfNewlyPressed(state.Buttons.Back, _OldState.Buttons.Back, Keys.None, EGamepadButton.Back);
            _AddIfNewlyPressed(state.Buttons.LeftStick, _OldState.Buttons.LeftStick, Keys.None, EGamepadButton.LeftStick);
            _AddIfNewlyPressed(state.Buttons.LeftShoulder, _OldState.Buttons.LeftShoulder, Keys.PageUp, EGamepadButton.LeftShoulder, true);
            _AddIfNewlyPressed(state.Buttons.RightShoulder, _OldState.Buttons.RightShoulder, Keys.PageDown, EGamepadButton.RightShoulder, true);

            foreach (var keyEvent in _PendingKeys)
            {
                AddKeyEvent(keyEvent);
            }

            _HandleMouse(state);

            _OldState = state;
        }

        private void _AddIfNewlyPressed(bool now, bool old, Keys key, EGamepadButton button, bool ctrl = false)
        {
            if (_IsNewlyPressed(now, old))
            {
                _PendingKeys.Add(_CreateKeyEvent(key, button, ctrl));
            }
        }

        private static SKeyEvent _CreateKeyEvent(Keys key, EGamepadButton button, bool ctrl = false)
        {
            return new SKeyEvent(ESender.Gamepad, false, false, ctrl, false, char.MinValue, key, button);
        }

        private void _HandleMouse(SGamePadState state)
        {
            var leftClick = _IsNewlyPressed(state.Buttons.RightStick, _OldState.Buttons.RightStick);

            var elapsedSeconds = _MouseTimer.IsRunning ? Math.Min((float)_MouseTimer.Elapsed.TotalSeconds, MaxMouseStepSeconds) : 0.0f;
            _MouseTimer.Restart();

            var x = state.ThumbSticks.Right.X;
            var y = state.ThumbSticks.Right.Y;
            _ApplyRadialDeadZone(ref x, ref y);

            var oldX = (int)_MouseX;
            var oldY = (int)_MouseY;

            var step = MouseSpeedPxPerSecond * elapsedSeconds;
            _MouseX = _Clamp(_MouseX + x * step, 0.0f, CSettings.RenderW - 1);
            _MouseY = _Clamp(_MouseY - y * step, 0.0f, CSettings.RenderH - 1);

            var moved = (int)_MouseX != oldX || (int)_MouseY != oldY;
            if (!moved && !leftClick)
            {
                return;
            }

            AddMouseEvent(new SMouseEvent(ESender.Gamepad, EModifier.None, (int)_MouseX, (int)_MouseY, leftClick, false, false, 0, false, false, false, false));
        }

        private static void _ApplyRadialDeadZone(ref float x, ref float y)
        {
            var length = (float)Math.Sqrt(x * x + y * y);
            if (length < RightStickDeadZone)
            {
                x = 0.0f;
                y = 0.0f;
                return;
            }

            var scaledLength = (Math.Min(length, 1.0f) - RightStickDeadZone) / (1.0f - RightStickDeadZone);
            var factor = scaledLength / length;
            x *= factor;
            y *= factor;
        }

        private static float _Clamp(float value, float min, float max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        private static bool _IsNewlyPressed(bool now, bool old)
        {
            return now && !old;
        }

        private static bool _IsAxisPressed(float value, bool wasPressed)
        {
            return value > (wasPressed ? StickReleaseThreshold : StickPressThreshold);
        }

        private static bool _IsTriggerPressed(float value, bool wasPressed)
        {
            return value >= (wasPressed ? TriggerReleaseThreshold : TriggerPressThreshold);
        }

        private struct SGamePadState
        {
            public struct SButtons
            {
                public bool A, B, X, Y, Back, Start, LeftShoulder, RightShoulder, LeftStick, RightStick;
            }

            public struct SDPad
            {
                public bool IsUp, IsDown, IsLeft, IsRight;
            }

            public struct SStick
            {
                public float X, Y;
            }

            public struct SThumbSticks
            {
                public SStick Left, Right;
            }

            public struct STriggers
            {
                public float Left, Right;
            }

            public SButtons Buttons;
            public SDPad DPad;
            public SThumbSticks ThumbSticks;
            public STriggers Triggers;

            public static SGamePadState Get(SDL_Gamepad* gamePad, bool nintendoLayout)
            {
                var state = new SGamePadState();
                state.Buttons.A = SDL3.SDL_GetGamepadButton(gamePad, nintendoLayout ? SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST : SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH);
                state.Buttons.B = SDL3.SDL_GetGamepadButton(gamePad, nintendoLayout ? SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH : SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST);
                state.Buttons.X = SDL3.SDL_GetGamepadButton(gamePad, nintendoLayout ? SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH : SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST);
                state.Buttons.Y = SDL3.SDL_GetGamepadButton(gamePad, nintendoLayout ? SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST : SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH);
                state.Buttons.Back = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_BACK);
                state.Buttons.Start = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_START);
                state.Buttons.LeftShoulder = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER);
                state.Buttons.RightShoulder = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER);
                state.Buttons.LeftStick = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK);
                state.Buttons.RightStick = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK);
                state.DPad.IsUp = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP);
                state.DPad.IsDown = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN);
                state.DPad.IsLeft = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT);
                state.DPad.IsRight = SDL3.SDL_GetGamepadButton(gamePad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT);
                state.ThumbSticks.Left.X = _GetAxis(gamePad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX);
                state.ThumbSticks.Left.Y = -_GetAxis(gamePad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY);
                state.ThumbSticks.Right.X = _GetAxis(gamePad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX);
                state.ThumbSticks.Right.Y = -_GetAxis(gamePad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY);
                state.Triggers.Left = _GetAxis(gamePad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER);
                state.Triggers.Right = _GetAxis(gamePad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER);
                return state;
            }

            private static float _GetAxis(SDL_Gamepad* gamePad, SDL_GamepadAxis axis)
            {
                return Math.Max(-1f, SDL3.SDL_GetGamepadAxis(gamePad, axis) / 32767f);
            }
        }

        private sealed class CRepeatingInput
        {
            private readonly SKeyEvent _Key;
            private readonly Func<SGamePadState, bool, bool> _IsPressed;
            private readonly Func<bool> _CanRepeat;
            private readonly Stopwatch _Timer = new Stopwatch();
            private bool _Pressed;
            private bool _Repeating;

            public CRepeatingInput(SKeyEvent key, Func<SGamePadState, bool, bool> isPressed, Func<bool> canRepeat = null)
            {
                _Key = key;
                _IsPressed = isPressed;
                _CanRepeat = canRepeat;
            }

            public void Update(SGamePadState state, ICollection<SKeyEvent> keys)
            {
                if (!_IsPressed(state, _Pressed))
                {
                    Reset();
                    return;
                }

                if (!_Pressed)
                {
                    keys.Add(_Key);
                    _Pressed = true;
                    _Repeating = false;
                    _Timer.Restart();
                    return;
                }

                if (_CanRepeat != null && !_CanRepeat())
                {
                    return;
                }

                var delay = _Repeating ? KeyRepeatDelayMs : InitialRepeatDelayMs;
                if (_Timer.ElapsedMilliseconds >= delay)
                {
                    keys.Add(_Key);
                    _Repeating = true;
                    _Timer.Restart();
                }
            }

            public void Reset()
            {
                _Pressed = false;
                _Repeating = false;
                _Timer.Reset();
            }
        }
    }
}
