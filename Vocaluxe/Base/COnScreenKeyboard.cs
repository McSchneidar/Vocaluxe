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
using Vocaluxe.Base.Fonts;
using VocaluxeLib;
using VocaluxeLib.Draw;

namespace Vocaluxe.Base
{
    static class COnScreenKeyboard
    {
        private enum EKeyType
        {
            Character,
            Shift,
            Symbols,
            Space,
            Backspace,
            Done
        }

        private sealed class CKey
        {
            public readonly EKeyType Type;
            public readonly string Text;
            public readonly int Column;
            public readonly int Span;

            public CKey(EKeyType type, string text, int column, int span)
            {
                Type = type;
                Text = text;
                Column = column;
                Span = span;
            }
        }

        private const string _Turkish = "Türkçe";
        private const int _Columns = 11;
        private const float _KeyWidth = 84f;
        private const float _KeyHeight = 68f;
        private const float _KeyGap = 8f;
        private const float _Padding = 24f;
        private const float _TextFieldHeight = 64f;
        private const float _BottomSpace = 108f;
        private const float _KeyFontHeight = 34f;
        private const float _TextFontHeight = 40f;
        private const float _PanelAlpha = 0.95f;

        private static readonly string[] _LettersEnglish = { "1234567890-", "qwertyuiop'", "asdfghjkl:;", "zxcvbnm,.?!" };
        private static readonly Dictionary<string, string[]> _LettersByLanguage = new Dictionary<string, string[]>
        {
            { "Deutsch", new[] { "1234567890ß", "qwertzuiopü", "asdfghjklöä", "yxcvbnm,.-'" } },
            { "Français", new[] { "1234567890-", "azertyuiopé", "qsdfghjklmè", "wxcvbn,.'àç" } },
            { "Čeština", new[] { "1234567890-", "qwertzuiopú", "asdfghjklůý", "yxcvbnm,.'ó", "ěščřžáíéďťň" } },
            { "Magyar", new[] { "1234567890-", "qwertzuiopő", "asdfghjkléá", "yxcvbnm,.'ű", "íóöúü?!:;" } },
            { "Português", new[] { "1234567890-", "qwertyuiopã", "asdfghjklçõ", "zxcvbnm,.?!", "áàâéêíóôúü'" } },
            { "Svenska", new[] { "1234567890-", "qwertyuiopå", "asdfghjklöä", "zxcvbnm,.'?" } },
            { _Turkish, new[] { "1234567890-", "qwertyuıopğ", "asdfghjklşi", "zxcvbnmöçü'", ",.?!:;" } }
        };
        private static readonly string[] _SymbolLetters = { "!?&#@()\"/+*", "éèêàáâçñóòô", "úùûíìîëïüöä", "ãåčďěğıňőõř", "šşťůűýžæø¿¡", "_%=<>[]~^$:" };

        private static readonly CFont _KeyFont = new CFont("Outline", EStyle.Bold, _KeyFontHeight);
        private static readonly CFont _TextFont = new CFont("Outline", EStyle.Normal, _TextFontHeight);

        private static readonly SGamepadHint[] _Hints =
        {
            new SGamepadHint(EGamepadButton.A, "TR_GAMEPAD_KEYBOARD_TYPE"),
            new SGamepadHint(EGamepadButton.X, "TR_GAMEPAD_KEYBOARD_DELETE"),
            new SGamepadHint(EGamepadButton.Y, "TR_GAMEPAD_KEYBOARD_SPACE"),
            new SGamepadHint(EGamepadButton.LeftShoulder, "TR_GAMEPAD_KEYBOARD_SHIFT"),
            new SGamepadHint(EGamepadButton.RightShoulder, "TR_GAMEPAD_KEYBOARD_SYMBOLS"),
            new SGamepadHint(EGamepadButton.Start, "TR_GAMEPAD_KEYBOARD_DONE"),
            new SGamepadHint(EGamepadButton.B, "TR_GAMEPAD_KEYBOARD_CANCEL")
        };

        private static readonly List<List<CKey>> _Rows = new List<List<CKey>>();
        private static readonly Stopwatch _CursorTimer = new Stopwatch();

        private static string _Text = "";
        private static int _MaxLength;
        private static string[] _ExtraKeys;
        private static Action<string> _OnChanged;
        private static Action<string> _OnDone;
        private static Action _OnCancel;
        private static bool _Shift;
        private static bool _ShowSymbols;
        private static int _Row;
        private static int _Index;

        private static volatile bool _IsOpen;

        public static bool IsOpen
        {
            get { return _IsOpen; }
        }

        public static SGamepadHint[] Hints
        {
            get { return _Hints; }
        }

        public static void Open(string text, int maxLength, string[] extraKeys, Action<string> onChanged, Action<string> onDone, Action onCancel)
        {
            _Text = text ?? "";
            _MaxLength = maxLength > 0 ? maxLength : int.MaxValue;
            _ExtraKeys = extraKeys;
            _OnChanged = onChanged;
            _OnDone = onDone;
            _OnCancel = onCancel;
            _Shift = _Text.Length == 0;
            _ShowSymbols = false;
            _BuildRows();
            _Row = 1;
            _Index = 0;
            _CursorTimer.Restart();
            _IsOpen = true;
        }

        public static bool HandleInput(SKeyEvent keyEvent)
        {
            if (!IsOpen)
            {
                return false;
            }

            if (keyEvent.KeyPressed && !char.IsControl(keyEvent.Unicode))
            {
                _Insert(keyEvent.Unicode.ToString());
                return true;
            }

            switch (keyEvent.GamepadButton)
            {
                case EGamepadButton.A:
                    _Press(_Rows[_Row][_Index]);
                    return true;
                case EGamepadButton.B:
                    Cancel();
                    return true;
                case EGamepadButton.X:
                    _Backspace();
                    return true;
                case EGamepadButton.Y:
                    _Insert(" ");
                    return true;
                case EGamepadButton.Start:
                    _Done();
                    return true;
                case EGamepadButton.LeftShoulder:
                    _Shift = !_Shift;
                    _BuildRows();
                    return true;
                case EGamepadButton.RightShoulder:
                    _ToggleSymbols();
                    return true;
                case EGamepadButton.None:
                    break;
                default:
                    return true;
            }

            switch (keyEvent.Key)
            {
                case Keys.Up:
                    _MoveVertical(-1);
                    break;
                case Keys.Down:
                    _MoveVertical(1);
                    break;
                case Keys.Left:
                    _Index = (_Index - 1 + _Rows[_Row].Count) % _Rows[_Row].Count;
                    break;
                case Keys.Right:
                    _Index = (_Index + 1) % _Rows[_Row].Count;
                    break;
                case Keys.Back:
                case Keys.Delete:
                    _Backspace();
                    break;
                case Keys.Enter:
                    _Done();
                    break;
                case Keys.Escape:
                    Cancel();
                    break;
            }

            return true;
        }

        public static bool HandleMouse(SMouseEvent mouseEvent)
        {
            if (!IsOpen)
            {
                return false;
            }

            if (mouseEvent.RB)
            {
                Cancel();
                return true;
            }

            for (var row = 0; row < _Rows.Count; row++)
            {
                for (var index = 0; index < _Rows[row].Count; index++)
                {
                    if (!CHelper.IsInBounds(_GetKeyRect(row, _Rows[row][index]), mouseEvent))
                    {
                        continue;
                    }

                    _Row = row;
                    _Index = index;
                    if (mouseEvent.LB)
                    {
                        _Press(_Rows[row][index]);
                    }

                    return true;
                }
            }

            return true;
        }

        public static void Draw()
        {
            if (!IsOpen)
            {
                return;
            }

            var panel = _GetPanelRect();
            var background = CGamepadHints.GetThemeColor("BackgroundColorAlpha", new SColorF(0f, 0f, 0f, 0.7f));
            CDraw.DrawRect(new SColorF(background.R, background.G, background.B, Math.Max(background.A, _PanelAlpha)), panel);

            var buttonTexture = CGamepadHints.GetThemeTexture("Button");
            var buttonColor = CGamepadHints.GetThemeColor("ButtonColor", new SColorF(1f, 1f, 1f, 0.3f));
            var selColor = CGamepadHints.GetThemeColor("ButtonSelColor", new SColorF(0.2f, 0.8f, 0.99f, 1f));
            var activeColor = new SColorF(selColor.R, selColor.G, selColor.B, selColor.A * 0.5f);
            var textColor = CGamepadHints.GetThemeColor("TextColor", new SColorF(1f, 1f, 1f, 1f));
            var textSelColor = CGamepadHints.GetThemeColor("ButtonTextSelColor", new SColorF(0.89f, 0.89f, 0.89f, 1f));

            var field = new SRectF(panel.X + _Padding, panel.Y + _Padding, panel.W - 2 * _Padding, _TextFieldHeight, CSettings.ZNear + 4);
            _DrawButton(buttonTexture, buttonColor, field);
            var cursor = _CursorTimer.ElapsedMilliseconds % 1000 < 500 ? "|" : "";
            var text = _FitText(_Text, field.W - 2 * _Padding);
            CFonts.DrawText(text + cursor, _TextFont, field.X + _Padding, field.Y + (field.H - _TextFontHeight) / 2f, CSettings.ZNear + 3, textColor);

            for (var row = 0; row < _Rows.Count; row++)
            {
                for (var index = 0; index < _Rows[row].Count; index++)
                {
                    var key = _Rows[row][index];
                    var rect = _GetKeyRect(row, key);
                    var selected = row == _Row && index == _Index;
                    var active = (key.Type == EKeyType.Shift && _Shift) || (key.Type == EKeyType.Symbols && _ShowSymbols);
                    _DrawButton(buttonTexture, selected ? selColor : active ? activeColor : buttonColor, rect);
                    var label = _GetLabel(key);
                    CFonts.DrawText(label, _KeyFont, rect.X + (rect.W - CFonts.GetTextWidth(label, _KeyFont)) / 2f, rect.Y + (rect.H - _KeyFontHeight) / 2f,
                                    CSettings.ZNear + 3, selected || active ? textSelColor : textColor);
                }
            }
        }

        private static void _DrawButton(CTextureRef texture, SColorF color, SRectF rect)
        {
            if (texture != null)
            {
                CDraw.DrawTexture(texture, rect, color);
            }
            else
            {
                CDraw.DrawRect(color, rect);
            }
        }

        private static void _BuildRows()
        {
            var selectedRow = _Row;
            var selectedIndex = _Index;
            var isLastRowSelected = selectedRow == _Rows.Count - 1;
            _Rows.Clear();

            string[] letters;
            if (_ShowSymbols)
            {
                letters = _SymbolLetters;
            }
            else if (!_LettersByLanguage.TryGetValue(CConfig.Config.Game.Language ?? "", out letters))
            {
                letters = _LettersEnglish;
            }

            foreach (var line in letters)
            {
                var row = new List<CKey>();
                for (var i = 0; i < line.Length; i++)
                {
                    row.Add(new CKey(EKeyType.Character, _Shift ? _ToUpper(line[i]) : line[i].ToString(), i, 1));
                }

                _Rows.Add(row);
            }

            if (_ExtraKeys != null && _ExtraKeys.Length > 0)
            {
                var row = new List<CKey>();
                for (var i = 0; i < _ExtraKeys.Length && i < _Columns; i++)
                {
                    row.Add(new CKey(EKeyType.Character, _ExtraKeys[i], i, 1));
                }

                _Rows.Add(row);
            }

            _Rows.Add(new List<CKey>
            {
                new CKey(EKeyType.Shift, "TR_GAMEPAD_KEYBOARD_SHIFT", 0, 2),
                new CKey(EKeyType.Symbols, _ShowSymbols ? "TR_GAMEPAD_KEYBOARD_LETTERS" : "TR_GAMEPAD_KEYBOARD_SYMBOLS", 2, 2),
                new CKey(EKeyType.Space, "TR_GAMEPAD_KEYBOARD_SPACE", 4, 3),
                new CKey(EKeyType.Backspace, "TR_GAMEPAD_KEYBOARD_DELETE", 7, 2),
                new CKey(EKeyType.Done, "TR_GAMEPAD_KEYBOARD_DONE", 9, 2)
            });

            _Row = isLastRowSelected ? _Rows.Count - 1 : Math.Min(selectedRow, _Rows.Count - 2);
            _Index = Math.Min(selectedIndex, _Rows[_Row].Count - 1);
        }

        private static string _ToUpper(char chr)
        {
            switch (chr)
            {
                case 'ı':
                    return "I";
                case 'i':
                    return CConfig.Config.Game.Language == _Turkish ? "İ" : "I";
                default:
                    return chr.ToString().ToUpperInvariant();
            }
        }

        private static string _GetLabel(CKey key)
        {
            return key.Text.StartsWith("TR_") ? CLanguage.Translate(key.Text) : key.Text;
        }

        private static SRectF _GetPanelRect()
        {
            var width = _Columns * _KeyWidth + (_Columns - 1) * _KeyGap + 2 * _Padding;
            var height = 2 * _Padding + _TextFieldHeight + _Padding + _Rows.Count * (_KeyHeight + _KeyGap) - _KeyGap;
            return new SRectF((CSettings.RenderW - width) / 2f, CSettings.RenderH - _BottomSpace - height, width, height, CSettings.ZNear + 5);
        }

        private static SRectF _GetKeyRect(int row, CKey key)
        {
            var panel = _GetPanelRect();
            var x = panel.X + _Padding + key.Column * (_KeyWidth + _KeyGap);
            var y = panel.Y + 2 * _Padding + _TextFieldHeight + row * (_KeyHeight + _KeyGap);
            return new SRectF(x, y, key.Span * _KeyWidth + (key.Span - 1) * _KeyGap, _KeyHeight, CSettings.ZNear + 4);
        }

        private static string _FitText(string text, float maxWidth)
        {
            while (text.Length > 0 && CFonts.GetTextWidth(text + "|", _TextFont) > maxWidth)
            {
                text = text.Substring(1);
            }

            return text;
        }

        private static void _MoveVertical(int direction)
        {
            var key = _Rows[_Row][_Index];
            var center = key.Column + key.Span / 2f;
            _Row = (_Row + direction + _Rows.Count) % _Rows.Count;
            var row = _Rows[_Row];
            _Index = row.Count - 1;
            for (var i = 0; i < row.Count; i++)
            {
                if (center < row[i].Column + row[i].Span)
                {
                    _Index = i;
                    break;
                }
            }
        }

        private static void _Press(CKey key)
        {
            switch (key.Type)
            {
                case EKeyType.Character:
                    _Insert(key.Text);
                    if (_Shift && key.Text.Length == 1 && char.IsLetter(key.Text[0]))
                    {
                        _Shift = false;
                        _BuildRows();
                    }

                    break;
                case EKeyType.Shift:
                    _Shift = !_Shift;
                    _BuildRows();
                    break;
                case EKeyType.Symbols:
                    _ToggleSymbols();
                    break;
                case EKeyType.Space:
                    _Insert(" ");
                    break;
                case EKeyType.Backspace:
                    _Backspace();
                    break;
                case EKeyType.Done:
                    _Done();
                    break;
            }
        }

        private static void _ToggleSymbols()
        {
            _ShowSymbols = !_ShowSymbols;
            _BuildRows();
        }

        private static void _Insert(string text)
        {
            if (_Text.Length + text.Length > _MaxLength)
            {
                return;
            }

            _Text += text;
            _CursorTimer.Restart();
            _OnChanged?.Invoke(_Text);
        }

        private static void _Backspace()
        {
            if (_Text.Length == 0)
            {
                return;
            }

            _Text = _Text.Substring(0, _Text.Length - 1);
            _CursorTimer.Restart();
            _OnChanged?.Invoke(_Text);
        }

        private static void _Done()
        {
            _IsOpen = false;
            _OnDone?.Invoke(_Text);
        }

        public static void Cancel()
        {
            if (!IsOpen)
            {
                return;
            }

            _IsOpen = false;
            _OnCancel?.Invoke();
        }
    }
}
