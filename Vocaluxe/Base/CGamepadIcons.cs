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
using SkiaSharp;
using Vocaluxe.Base.Fonts;
using Vocaluxe.Lib.Input;
using VocaluxeLib;
using VocaluxeLib.Draw;

namespace Vocaluxe.Base
{
    static class CGamepadIcons
    {
        private const int _Size = 128;
        private const float _LabelSize = 64f;
        private const float _PillLabelSize = 50f;
        private const float _OutlineWidth = 6f;
        private const float _Inset = 4f;
        private const float _CircleRadius = 54f;

        private static readonly SKColor _OutlineColor = new SKColor(0, 0, 0, 160);
        private static readonly Dictionary<string, CTextureRef> _Textures = new Dictionary<string, CTextureRef>();

        public static EGamepadType CurrentType
        {
            get { return CGamePad.ConnectedType; }
        }

        public static CTextureRef GetBackground(EGamepadButton button)
        {
            return _Get(button, false);
        }

        public static CTextureRef GetLabel(EGamepadButton button)
        {
            return _Get(button, true);
        }

        public static void Close()
        {
            foreach (var texture in _Textures.Values)
            {
                var tex = texture;
                CDraw.RemoveTexture(ref tex);
            }

            _Textures.Clear();
        }

        private static CTextureRef _Get(EGamepadButton button, bool label)
        {
            var type = CurrentType;
            var key = type + "_" + button + (label ? "_Label" : "_Background");
            CTextureRef texture;
            if (_Textures.TryGetValue(key, out texture))
            {
                return texture;
            }

            using (var bitmap = _Render(type, button, label))
            {
                texture = CDraw.AddTexture(bitmap);
            }

            _Textures.Add(key, texture);
            return texture;
        }

        private static SKBitmap _Render(EGamepadType type, EGamepadButton button, bool label)
        {
            switch (button)
            {
                case EGamepadButton.A:
                case EGamepadButton.B:
                case EGamepadButton.X:
                case EGamepadButton.Y:
                    return _RenderFaceButton(type, button, label);
                case EGamepadButton.LeftStick:
                case EGamepadButton.RightStick:
                    return _RenderStick(_GetLabel(type, button), label);
                default:
                    return _RenderPill(_GetLabel(type, button), label);
            }
        }

        private static SKBitmap _RenderFaceButton(EGamepadType type, EGamepadButton button, bool label)
        {
            var bitmap = _CreateBitmap(_Size, _Size);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                const float center = _Size / 2f;
                if (!label)
                {
                    _FillShape(canvas, (c, paint) => c.DrawCircle(center, center, _CircleRadius, paint));
                }
                else if (_IsPlayStation(type))
                {
                    _DrawPlayStationSymbol(canvas, button);
                }
                else
                {
                    _DrawCenteredText(canvas, button.ToString(), _LabelSize, _Size, _Size);
                }
            }

            return bitmap;
        }

        private static void _DrawPlayStationSymbol(SKCanvas canvas, EGamepadButton button)
        {
            using (var outline = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 9 + _OutlineWidth, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, Color = _OutlineColor })
            using (var pen = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 9, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, Color = SKColors.White })
            {
                _DrawPlayStationSymbol(canvas, button, outline);
                _DrawPlayStationSymbol(canvas, button, pen);
            }
        }

        private static void _DrawPlayStationSymbol(SKCanvas canvas, EGamepadButton button, SKPaint pen)
        {
            const float center = _Size / 2f;
            const float r = _Size * 0.2f;
            switch (button)
            {
                case EGamepadButton.A:
                    canvas.DrawLine(center - r, center - r, center + r, center + r, pen);
                    canvas.DrawLine(center - r, center + r, center + r, center - r, pen);
                    break;
                case EGamepadButton.B:
                    canvas.DrawCircle(center, center, r, pen);
                    break;
                case EGamepadButton.X:
                    canvas.DrawRect(center - r, center - r, 2 * r, 2 * r, pen);
                    break;
                case EGamepadButton.Y:
                    using (var builder = new SKPathBuilder())
                    {
                        builder.MoveTo(center, center - r * 1.1f);
                        builder.LineTo(center + r * 1.1f, center + r * 0.8f);
                        builder.LineTo(center - r * 1.1f, center + r * 0.8f);
                        builder.Close();
                        using (var path = builder.Detach())
                        {
                            canvas.DrawPath(path, pen);
                        }
                    }

                    break;
            }
        }

        private static SKBitmap _RenderStick(string text, bool label)
        {
            var bitmap = _CreateBitmap(_Size, _Size);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                const float center = _Size / 2f;
                if (label)
                {
                    _DrawCenteredText(canvas, text, _PillLabelSize * 0.8f, _Size, _Size);
                }
                else
                {
                    _FillShape(canvas, (c, paint) => c.DrawCircle(center, center, _CircleRadius, paint));
                    using (var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4, BlendMode = SKBlendMode.Clear })
                    {
                        canvas.DrawCircle(center, center, _CircleRadius - 12, ring);
                    }
                }
            }

            return bitmap;
        }

        private static SKBitmap _RenderPill(string text, bool label)
        {
            float textWidth;
            using (var font = _CreateFont(_PillLabelSize))
            {
                textWidth = font.MeasureText(text);
            }

            var width = (int)Math.Max(_Size, Math.Ceiling(textWidth + 56));
            var bitmap = _CreateBitmap(width, _Size);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                if (label)
                {
                    _DrawCenteredText(canvas, text, _PillLabelSize, width, _Size);
                }
                else
                {
                    var rect = new SKRect(_Inset, 14, width - _Inset, _Size - 14);
                    _FillShape(canvas, (c, paint) => c.DrawRoundRect(rect, 32, 32, paint));
                }
            }

            return bitmap;
        }

        private static void _FillShape(SKCanvas canvas, Action<SKCanvas, SKPaint> draw)
        {
            using (var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = SKColors.White })
            {
                draw(canvas, fill);
            }
        }

        private static SKBitmap _CreateBitmap(int width, int height)
        {
            return new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        }

        private static SKFont _CreateFont(float size)
        {
            return new SKFont(CFonts.GetTypeface(new CFont("Outline", EStyle.Bold, size)), size) { Edging = SKFontEdging.Antialias, Subpixel = true };
        }

        private static void _DrawCenteredText(SKCanvas canvas, string text, float size, int width, int height)
        {
            using (var font = _CreateFont(size))
            using (var outline = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = _OutlineWidth, StrokeJoin = SKStrokeJoin.Round, Color = _OutlineColor })
            using (var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = SKColors.White })
            {
                SKRect bounds;
                font.MeasureText(text, out bounds);
                var x = (width - bounds.Width) / 2f - bounds.Left;
                var y = (height - bounds.Height) / 2f - bounds.Top;
                canvas.DrawText(text, x, y, SKTextAlign.Left, font, outline);
                canvas.DrawText(text, x, y, SKTextAlign.Left, font, fill);
            }
        }

        private static bool _IsPlayStation(EGamepadType type)
        {
            return type == EGamepadType.PlayStation3 || type == EGamepadType.PlayStation4 || type == EGamepadType.PlayStation5;
        }

        private static string _GetLabel(EGamepadType type, EGamepadButton button)
        {
            var playStation = _IsPlayStation(type);
            var nintendo = type == EGamepadType.Nintendo;
            switch (button)
            {
                case EGamepadButton.LeftShoulder:
                    return playStation ? "L1" : nintendo ? "L" : "LB";
                case EGamepadButton.RightShoulder:
                    return playStation ? "R1" : nintendo ? "R" : "RB";
                case EGamepadButton.LeftTrigger:
                    return playStation ? "L2" : nintendo ? "ZL" : "LT";
                case EGamepadButton.RightTrigger:
                    return playStation ? "R2" : nintendo ? "ZR" : "RT";
                case EGamepadButton.LeftStick:
                    return playStation ? "L3" : "LS";
                case EGamepadButton.RightStick:
                    return playStation ? "R3" : "RS";
                case EGamepadButton.Start:
                    switch (type)
                    {
                        case EGamepadType.Xbox:
                            return "Menu";
                        case EGamepadType.PlayStation3:
                            return "Start";
                        case EGamepadType.PlayStation4:
                        case EGamepadType.PlayStation5:
                            return "Options";
                        case EGamepadType.Nintendo:
                            return "+";
                        default:
                            return "Start";
                    }

                case EGamepadButton.Back:
                    switch (type)
                    {
                        case EGamepadType.Xbox:
                            return "View";
                        case EGamepadType.PlayStation3:
                            return "Select";
                        case EGamepadType.PlayStation4:
                            return "Share";
                        case EGamepadType.PlayStation5:
                            return "Create";
                        case EGamepadType.Nintendo:
                            return "−";
                        default:
                            return "Back";
                    }

                default:
                    return button.ToString();
            }
        }
    }
}
