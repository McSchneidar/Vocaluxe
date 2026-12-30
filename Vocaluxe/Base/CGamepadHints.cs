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

using System.Collections.Generic;
using System.Linq;
using Vocaluxe.Base.Fonts;
using Vocaluxe.Base.ThemeSystem;
using VocaluxeLib;
using VocaluxeLib.Draw;
using VocaluxeLib.Menu;

namespace Vocaluxe.Base
{
    static class CGamepadHints
    {
        private const float _BarX = 60f;
        private const float _BarY = CSettings.RenderH - 30f;
        private const float _BottomAreaY = CSettings.RenderH - 220f;
        private const float _BarFontHeight = 24f;
        private const float _BarIconHeight = 34f;
        private const float _TextIconScale = 1.1f;
        private const float _IconGap = 8f;
        private const float _ItemGap = 32f;
        private const float _OverlayWidth = 900f;
        private const float _OverlayRowHeight = 60f;
        private const float _OverlayFontHeight = 32f;
        private const float _OverlayIconHeight = 44f;
        private const float _OverlayPadding = 40f;
        private const float _OverlayTitleHeight = 48f;

        private static readonly CFont _BarFont = new CFont("Outline", EStyle.Normal, _BarFontHeight);
        private static readonly CFont _OverlayFont = new CFont("Outline", EStyle.Normal, _OverlayFontHeight);
        private static readonly CFont _TitleFont = new CFont("Outline", EStyle.Bold, _OverlayTitleHeight);
        private static readonly SColorF _DimColor = new SColorF(0f, 0f, 0f, 0.5f);

        private static readonly SGamepadHint[] _GeneralHints =
        {
            new SGamepadHint(EGamepadButton.RightStick, "TR_GAMEPAD_MOUSE")
        };

        public static readonly SGamepadHint PageHint = new SGamepadHint(EGamepadButton.LeftTrigger, EGamepadButton.RightTrigger, "TR_GAMEPAD_PAGE", true);

        private static readonly SGamepadHint _HelpHint = new SGamepadHint(EGamepadButton.Back, "TR_GAMEPAD_HELP");

        private static SGamepadHint[] _OverlayHints;
        private static List<SGamepadHint> _OverlayRows;
        private static bool _GamepadActive;
        private static bool _OverlayVisible;
        private static bool _IgnoreKeyPress;

        public static bool IsVisible
        {
            get
            {
                switch (CConfig.Config.Theme.GamepadHints)
                {
                    case EGamepadHints.TR_CONFIG_GAMEPADHINTS_ALWAYS:
                        return true;
                    case EGamepadHints.TR_CONFIG_GAMEPADHINTS_AUTO:
                        return _GamepadActive;
                    default:
                        return false;
                }
            }
        }

        public static bool IsOverlayVisible
        {
            get { return _OverlayVisible; }
        }

        public static bool IsBarVisible(SGamepadHint[] hints)
        {
            return IsVisible && !CGraphics.IsPopupOpen && HasExtraHints(hints);
        }

        public static void OnKeyEvent(SKeyEvent keyEvent)
        {
            if (keyEvent.Sender == ESender.Gamepad)
            {
                _GamepadActive = true;
            }
            else if (keyEvent.Sender == ESender.Keyboard || keyEvent.Sender == ESender.Remote)
            {
                _GamepadActive = false;
            }
        }

        public static void OnMouseEvent(SMouseEvent mouseEvent)
        {
            if (mouseEvent.Sender == ESender.Mouse)
            {
                _GamepadActive = false;
            }
            else if (mouseEvent.Sender == ESender.Gamepad)
            {
                _GamepadActive = true;
            }
        }

        public static bool HandleInput(SKeyEvent keyEvent, SGamepadHint[] hints)
        {
            if (_IgnoreKeyPress && keyEvent.Sender == ESender.Keyboard)
            {
                if (keyEvent.KeyPressed)
                {
                    return true;
                }

                _IgnoreKeyPress = false;
            }

            if (_OverlayVisible)
            {
                if (!keyEvent.KeyPressed)
                {
                    _OverlayVisible = false;
                    _IgnoreKeyPress = keyEvent.Sender == ESender.Keyboard;
                }

                return true;
            }

            if (keyEvent.GamepadButton != EGamepadButton.Back || hints.Length == 0 || !IsVisible)
            {
                return false;
            }

            _OverlayVisible = true;
            return true;
        }

        public static bool HandleMouse(SMouseEvent mouseEvent)
        {
            if (!_OverlayVisible)
            {
                return false;
            }

            if (mouseEvent.LB || mouseEvent.RB)
            {
                _OverlayVisible = false;
            }

            return true;
        }

        public static bool HasExtraHints(SGamepadHint[] hints)
        {
            foreach (var hint in hints)
            {
                if (!hint.HelpOnly && hint.Button != EGamepadButton.A && hint.Button != EGamepadButton.B)
                {
                    return true;
                }
            }

            return false;
        }

        private static float _GetBarX(IMenu screen)
        {
            var x = screen == null ? float.NaN : screen.GetGamepadHintsX(_BottomAreaY);
            return float.IsNaN(x) ? _BarX : x;
        }

        public static void Draw(SGamepadHint[] hints, IMenu screen)
        {
            if (hints.Length == 0)
            {
                _OverlayVisible = false;
                return;
            }

            if (_OverlayVisible)
            {
                _DrawOverlay(hints);
                return;
            }

            if (IsBarVisible(hints))
            {
                _DrawBar(hints, _GetBarX(screen));
            }
        }

        public static SColorF GetThemeColor(string name, SColorF fallback)
        {
            CTheme theme;
            SColorF color;
            return CThemes.CurrentThemes.TryGetValue(-1, out theme) && theme.CurrentSkin != null && theme.CurrentSkin.GetColor(name, out color) ? color : fallback;
        }

        public static CTextureRef GetThemeTexture(string name)
        {
            CTheme theme;
            return CThemes.CurrentThemes.TryGetValue(-1, out theme) && theme.CurrentSkin != null ? theme.CurrentSkin.GetTexture(name) : null;
        }

        private static SColorF _TextColor
        {
            get { return GetThemeColor("TextColor", new SColorF(1f, 1f, 1f, 1f)); }
        }

        private static void _DrawBar(SGamepadHint[] hints, float x)
        {
            foreach (var hint in hints.Where(hint => !hint.HelpOnly))
            {
                x = _DrawHint(hint, x, _BarY, _BarFontHeight, _BarIconHeight, _BarFont, CSettings.ZNear + 1, _TextColor) + _ItemGap;
            }

            _DrawHint(_HelpHint, x, _BarY, _BarFontHeight, _BarIconHeight, _BarFont, CSettings.ZNear + 1, _TextColor);
        }

        public static void DrawCentered(SGamepadHint[] hints, float centerX, float y, float fontHeight, float z, SColorF color)
        {
            var font = new CFont("Outline", EStyle.Normal, fontHeight);
            var iconHeight = fontHeight * _TextIconScale;
            var x = centerX - (hints.Sum(hint => _GetHintWidth(hint, iconHeight, font)) + _ItemGap * (hints.Length - 1)) / 2f;
            foreach (var hint in hints)
            {
                x = _DrawHint(hint, x, y, fontHeight, iconHeight, font, z, color) + _ItemGap;
            }
        }

        private static float _GetHintWidth(SGamepadHint hint, float iconHeight, CFont font)
        {
            var width = iconHeight * CGamepadIcons.GetBackground(hint.Button).OrigAspect + _IconGap + CFonts.GetTextWidth(CLanguage.Translate(hint.Text), font);
            if (hint.SecondButton != EGamepadButton.None)
            {
                width += iconHeight * CGamepadIcons.GetBackground(hint.SecondButton).OrigAspect + _IconGap / 2;
            }

            return width;
        }

        private static List<SGamepadHint> _GetOverlayRows(SGamepadHint[] hints)
        {
            if (hints == _OverlayHints)
            {
                return _OverlayRows;
            }

            var rows = hints.Concat(_GeneralHints.Where(general => hints.All(hint => hint.Button != general.Button))).ToList();
            rows.Add(new SGamepadHint(EGamepadButton.Back, "TR_GAMEPAD_CLOSEHELP"));
            _OverlayHints = hints;
            _OverlayRows = rows;
            return rows;
        }

        private static void _DrawOverlay(SGamepadHint[] hints)
        {
            var rows = _GetOverlayRows(hints);

            CDraw.DrawRect(_DimColor, new SRectF(0, 0, CSettings.RenderW, CSettings.RenderH, CSettings.ZNear + 3));

            var height = _OverlayPadding * 2 + _OverlayTitleHeight + _OverlayPadding / 2 + rows.Count * _OverlayRowHeight;
            var x = (CSettings.RenderW - _OverlayWidth) / 2f;
            var y = (CSettings.RenderH - height) / 2f;
            CDraw.DrawRect(GetThemeColor("BackgroundColorAlpha", new SColorF(0f, 0f, 0f, 0.7f)), new SRectF(x, y, _OverlayWidth, height, CSettings.ZNear + 2));

            var title = CLanguage.Translate("TR_GAMEPAD_HELPTITLE");
            CFonts.DrawText(title, _TitleFont, (CSettings.RenderW - CFonts.GetTextWidth(title, _TitleFont)) / 2f, y + _OverlayPadding, CSettings.ZNear + 1, _TextColor);

            var rowY = y + _OverlayPadding + _OverlayTitleHeight + _OverlayPadding / 2;
            foreach (var row in rows)
            {
                _DrawHint(row, x + _OverlayPadding, rowY + (_OverlayRowHeight - _OverlayFontHeight) / 2f, _OverlayFontHeight, _OverlayIconHeight, _OverlayFont, CSettings.ZNear + 1, _TextColor);
                rowY += _OverlayRowHeight;
            }
        }

        private static float _DrawHint(SGamepadHint hint, float x, float textY, float fontHeight, float iconHeight, CFont font, float z, SColorF color)
        {
            var buttonColor = GetThemeColor("ButtonColor", new SColorF(1f, 1f, 1f, 0.3f));
            var iconY = textY + (fontHeight - iconHeight) / 2f;
            x = _DrawIcon(hint.Button, x, iconY, iconHeight, z, buttonColor, color);
            if (hint.SecondButton != EGamepadButton.None)
            {
                x = _DrawIcon(hint.SecondButton, x + _IconGap / 2, iconY, iconHeight, z, buttonColor, color);
            }

            x += _IconGap;
            var text = CLanguage.Translate(hint.Text);
            CFonts.DrawText(text, font, x, textY, z, color);
            return x + CFonts.GetTextWidth(text, font);
        }

        private static float _DrawIcon(EGamepadButton button, float x, float y, float height, float z, SColorF backgroundColor, SColorF labelColor)
        {
            var background = CGamepadIcons.GetBackground(button);
            var width = height * background.OrigAspect;
            CDraw.DrawTexture(background, new SRectF(x, y, width, height, z), backgroundColor);
            CDraw.DrawTexture(CGamepadIcons.GetLabel(button), new SRectF(x, y, width, height, z - 0.5f), labelColor);
            return x + width;
        }
    }
}
