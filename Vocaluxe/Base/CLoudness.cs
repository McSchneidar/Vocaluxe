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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Vocaluxe.Lib.Database;
using Vocaluxe.Lib.Sound;
using VocaluxeLib;
using VocaluxeLib.Log;

namespace Vocaluxe.Base
{
    static class CLoudness
    {
        private const float _TargetLoudness = -14f;
        private const float _MaxBoost = 6f;
        private const int _CommitInterval = 20;

        private static CLoudnessDB _DB;
        private static readonly ConcurrentDictionary<string, SLoudnessEntry> _Entries = new ConcurrentDictionary<string, SLoudnessEntry>(StringComparer.OrdinalIgnoreCase);
        private static ConcurrentDictionary<string, string> _References = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly object _ThreadLock = new object();
        private static Thread _Thread;
        private static volatile bool _Stop;
        private static volatile bool _Restart;

        private static bool _Enabled
        {
            get { return CConfig.Config.Sound.LoudnessNormalization == EOffOn.TR_CONFIG_ON; }
        }

        public static void Init()
        {
            var db = new CLoudnessDB(Path.Combine(CSettings.DataFolder, CSettings.FileNameLoudnessDB));
            if (!db.Init())
            {
                CLog.Error("Error initializing Loudness-DB");
                return;
            }

            foreach (var entry in db.LoadAll())
            {
                _Entries[entry.Key] = entry.Value;
            }

            _DB = db;
        }

        public static void Close()
        {
            _Stop = true;

            Thread thread;
            lock (_ThreadLock)
            {
                thread = _Thread;
            }

            if (thread != null)
            {
                thread.Join(5000);
            }

            if (_DB != null)
            {
                _DB.Close();
                _DB = null;
            }
        }

        public static void StartAnalysis()
        {
            if (!_Enabled || _DB == null)
            {
                return;
            }

            lock (_ThreadLock)
            {
                if (_Thread != null)
                {
                    _Restart = true;
                    return;
                }

                _StartThread();
            }
        }

        private static void _StartThread()
        {
            _Restart = false;
            _Thread = new Thread(_Analyze) { Name = "LoudnessAnalyzer", IsBackground = true, Priority = ThreadPriority.Lowest };
            _Thread.Start();
        }

        public static float GetGain(string file)
        {
            if (!_Enabled || string.IsNullOrEmpty(file))
            {
                return 1f;
            }

            if (_References.TryGetValue(file, out var reference))
            {
                file = reference;
            }

            if (!_Entries.TryGetValue(file, out var entry) || !_IsUpToDate(file, entry))
            {
                return 1f;
            }

            var gainDb = _TargetLoudness - entry.Loudness;
            if (gainDb > 0f)
            {
                gainDb = Math.Min(gainDb, _MaxBoost);
                if (entry.Peak > 0f)
                {
                    gainDb = Math.Max(0f, Math.Min(gainDb, (float)(-20.0 * Math.Log10(entry.Peak))));
                }
            }

            return (float)Math.Pow(10.0, gainDb / 20.0);
        }

        private static bool _IsUpToDate(string file, SLoudnessEntry entry)
        {
            try
            {
                var info = new FileInfo(file);
                return info.Exists && info.Length == entry.FileSize && info.LastWriteTimeUtc.Ticks == entry.LastWrite;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static List<string> _CollectFiles()
        {
            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var references = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var song in CSongs.AllSongs.ToList())
            {
                string reference = null;
                if (!string.IsNullOrEmpty(song.Audio) && File.Exists(song.GetMP3()))
                {
                    reference = song.GetMP3();
                }
                else if (song.HasInstrumental() && File.Exists(song.GetInstrumental()))
                {
                    reference = song.GetInstrumental();
                }

                if (reference == null)
                {
                    continue;
                }

                if (seen.Add(reference))
                {
                    files.Add(reference);
                }

                if (song.HasInstrumental())
                {
                    references[song.GetInstrumental()] = reference;
                }

                if (song.HasVocals())
                {
                    references[song.GetVocals()] = reference;
                }
            }

            _References = references;
            return files;
        }

        private static void _Analyze()
        {
            var db = _DB;
            var measured = 0;
            try
            {
                foreach (var file in _CollectFiles())
                {
                    if (_Stop || _Restart)
                    {
                        break;
                    }

                    if (_Entries.TryGetValue(file, out var cached) && _IsUpToDate(file, cached))
                    {
                        continue;
                    }

                    var info = new FileInfo(file);
                    if (!info.Exists || !CLoudnessMeter.Measure(file, () => _Stop || _Restart, out var loudness, out var peak))
                    {
                        continue;
                    }

                    var entry = new SLoudnessEntry { FileSize = info.Length, LastWrite = info.LastWriteTimeUtc.Ticks, Loudness = loudness, Peak = peak };
                    _Entries[file] = entry;
                    db.Store(file, entry);
                    if (++measured % _CommitInterval == 0)
                    {
                        db.Commit();
                    }
                }

                db.Commit();
                if (measured > 0)
                {
                    CLog.Information("Measured loudness of {Count} songs", CLog.Params(measured));
                }
            }
            catch (Exception e)
            {
                CLog.Error(e, "Error measuring song loudness");
            }
            finally
            {
                lock (_ThreadLock)
                {
                    _Thread = null;
                    if (_Restart && !_Stop)
                    {
                        _StartThread();
                    }
                }
            }
        }
    }
}
