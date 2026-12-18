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
using FFmpeg.AutoGen.Abstractions;
using Vocaluxe.Lib.Sound.Playback.Decoder;

namespace Vocaluxe.Lib.Sound
{
    static class CLoudnessMeter
    {
        private const double _BlockSeconds = 0.4;
        private const int _SubBlocksPerBlock = 4;
        private const double _AbsoluteGate = -70.0;
        private const double _RelativeGate = -10.0;
        private const double _SurroundWeight = 1.41;

        private sealed class CBiquad
        {
            private readonly double _B0, _B1, _B2, _A1, _A2;
            private double _X1, _X2, _Y1, _Y2;

            public CBiquad(double b0, double b1, double b2, double a1, double a2)
            {
                _B0 = b0;
                _B1 = b1;
                _B2 = b2;
                _A1 = a1;
                _A2 = a2;
            }

            public double Process(double x)
            {
                var y = _B0 * x + _B1 * _X1 + _B2 * _X2 - _A1 * _Y1 - _A2 * _Y2;
                _X2 = _X1;
                _X1 = x;
                _Y2 = _Y1;
                _Y1 = y;
                return y;
            }
        }

        private static CBiquad _CreateShelf(int sampleRate)
        {
            const double f0 = 1681.974450955533;
            const double g = 3.999843853973347;
            const double q = 0.7071752369554196;
            var k = Math.Tan(Math.PI * f0 / sampleRate);
            var vh = Math.Pow(10.0, g / 20.0);
            var vb = Math.Pow(vh, 0.4996667741545416);
            var a0 = 1.0 + k / q + k * k;
            return new CBiquad((vh + vb * k / q + k * k) / a0, 2.0 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0, 2.0 * (k * k - 1.0) / a0, (1.0 - k / q + k * k) / a0);
        }

        private static CBiquad _CreateHighPass(int sampleRate)
        {
            const double f0 = 38.13547087602444;
            const double q = 0.5003270373238773;
            var k = Math.Tan(Math.PI * f0 / sampleRate);
            var a0 = 1.0 + k / q + k * k;
            return new CBiquad(1.0, -2.0, 1.0, 2.0 * (k * k - 1.0) / a0, (1.0 - k / q + k * k) / a0);
        }

        public static bool Measure(string fileName, Func<bool> cancel, out float loudness, out float peak)
        {
            loudness = 0f;
            peak = 0f;

            var decoder = new CAudioDecoderFFmpeg();
            if (!decoder.Open(fileName))
            {
                return false;
            }

            try
            {
                var format = decoder.GetFormatInfo();
                var channels = format.ChannelCount;
                var sampleRate = format.SamplesPerSecond;
                if (channels <= 0 || sampleRate <= 0)
                {
                    return false;
                }

                var shelves = new CBiquad[channels];
                var highPasses = new CBiquad[channels];
                for (var c = 0; c < channels; c++)
                {
                    shelves[c] = _CreateShelf(sampleRate);
                    highPasses[c] = _CreateHighPass(sampleRate);
                }

                var channelWeights = _GetChannelWeights(decoder.GetChannels(), channels);
                var subBlockFrames = (int)(sampleRate * _BlockSeconds / _SubBlocksPerBlock);
                var subBlocks = new List<double>();
                var subBlockSum = 0.0;
                var subBlockCount = 0;
                var maxSample = 0;
                var channel = 0;

                while (true)
                {
                    if (cancel())
                    {
                        return false;
                    }

                    decoder.Decode(out var buffer, out _);
                    if (buffer == null)
                    {
                        if (!decoder.EndOfFile)
                        {
                            return false;
                        }

                        break;
                    }

                    for (var i = 0; i + 1 < buffer.Length; i += 2)
                    {
                        var sample = (short)(buffer[i] | (buffer[i + 1] << 8));
                        var abs = Math.Abs((int)sample);
                        if (abs > maxSample)
                        {
                            maxSample = abs;
                        }

                        var filtered = highPasses[channel].Process(shelves[channel].Process(sample / 32768.0));
                        subBlockSum += channelWeights[channel] * filtered * filtered;

                        if (++channel < channels)
                        {
                            continue;
                        }

                        channel = 0;
                        if (++subBlockCount == subBlockFrames)
                        {
                            subBlocks.Add(subBlockSum / subBlockFrames);
                            subBlockSum = 0.0;
                            subBlockCount = 0;
                        }
                    }
                }

                var blocks = new List<double>();
                for (var i = 0; i + _SubBlocksPerBlock <= subBlocks.Count; i++)
                {
                    var sum = 0.0;
                    for (var j = 0; j < _SubBlocksPerBlock; j++)
                    {
                        sum += subBlocks[i + j];
                    }

                    blocks.Add(sum / _SubBlocksPerBlock);
                }

                var absoluteThreshold = _ToEnergy(_AbsoluteGate);
                var gated = blocks.FindAll(e => e > absoluteThreshold);
                if (gated.Count == 0)
                {
                    return false;
                }

                var relativeThreshold = _Average(gated) * Math.Pow(10.0, _RelativeGate / 10.0);
                gated = gated.FindAll(e => e > relativeThreshold);
                if (gated.Count == 0)
                {
                    return false;
                }

                loudness = (float)_ToLufs(_Average(gated));
                peak = maxSample / 32768f;
                return true;
            }
            finally
            {
                decoder.Close();
            }
        }

        private static double[] _GetChannelWeights(AVChannel[] layout, int channels)
        {
            var weights = new double[channels];
            for (var c = 0; c < channels; c++)
            {
                if (channels == 1)
                {
                    weights[c] = 2.0;
                    continue;
                }

                switch (c < layout.Length ? layout[c] : AVChannel.AV_CHAN_NONE)
                {
                    case AVChannel.AV_CHAN_LOW_FREQUENCY:
                    case AVChannel.AV_CHAN_LOW_FREQUENCY_2:
                        weights[c] = 0.0;
                        break;
                    case AVChannel.AV_CHAN_SIDE_LEFT:
                    case AVChannel.AV_CHAN_SIDE_RIGHT:
                    case AVChannel.AV_CHAN_BACK_LEFT:
                    case AVChannel.AV_CHAN_BACK_RIGHT:
                        weights[c] = _SurroundWeight;
                        break;
                    default:
                        weights[c] = 1.0;
                        break;
                }
            }

            return weights;
        }

        private static double _Average(List<double> values)
        {
            var sum = 0.0;
            foreach (var value in values)
            {
                sum += value;
            }

            return sum / values.Count;
        }

        private static double _ToEnergy(double lufs)
        {
            return Math.Pow(10.0, (lufs + 0.691) / 10.0);
        }

        private static double _ToLufs(double energy)
        {
            return -0.691 + 10.0 * Math.Log10(energy);
        }
    }
}
