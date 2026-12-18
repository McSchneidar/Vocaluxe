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
using VocaluxeLib.Songs;

namespace Vocaluxe.Base
{
    static class CLoudness
    {
        private const float _TargetLoudness = -16f;
        private const float _MaxBoost = 6f;
        private const float _Headroom = 1f;
        private const int _CommitInterval = 20;
        private const int _PauseSleepMs = 100;

        private static CLoudnessDB _DB;
        private static readonly ConcurrentDictionary<string, SLoudnessEntry> _Entries = new ConcurrentDictionary<string, SLoudnessEntry>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, SLoudnessEntry> _Verified = new ConcurrentDictionary<string, SLoudnessEntry>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, bool> _Failed = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        private static volatile Dictionary<string, string> _References = new Dictionary<string, string>(StringComparer.Ordinal);

        private static readonly object _ThreadLock = new object();
        private static Thread _Thread;
        private static volatile bool _Stop;
        private static volatile bool _Restart;
        private static volatile bool _Paused;
        private static string _PriorityFile;
        private static CSong _LastPrioritizedSong;
        private static int _Version;

        private static bool _Enabled
        {
            get { return CConfig.Config.Sound.LoudnessNormalization == EOffOn.TR_CONFIG_ON; }
        }

        public static int Version
        {
            get { return Volatile.Read(ref _Version); }
        }

        public static bool Paused
        {
            get { return _Paused; }
            set { _Paused = value; }
        }

        public static void Init()
        {
            var db = new CLoudnessDB(Path.Combine(CSettings.DataFolder, CSettings.FileNameLoudnessDB));
            if (!db.Init())
            {
                CLog.Error("Error initializing Loudness-DB");
                db.Close();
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
            Interlocked.Increment(ref _Version);
            if (!_Enabled || _DB == null || !CSongs.SongsLoaded)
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

        public static void Prioritize(CSong song)
        {
            if (!_Enabled || song == null || song == _LastPrioritizedSong)
            {
                return;
            }

            var references = _References;
            if (!references.TryGetValue(song.GetMP3(), out var reference) && (!song.HasInstrumental() || !references.TryGetValue(song.GetInstrumental(), out reference)))
            {
                return;
            }

            _LastPrioritizedSong = song;
            _Prioritize(reference);
        }

        private static void _Prioritize(string file)
        {
            if (!_Enabled || _DB == null || string.IsNullOrEmpty(file) || _Failed.ContainsKey(file) || _Verified.ContainsKey(file) || file == Volatile.Read(ref _PriorityFile))
            {
                return;
            }

            Volatile.Write(ref _PriorityFile, file);
            if (!CSongs.SongsLoaded)
            {
                return;
            }

            lock (_ThreadLock)
            {
                if (_Thread == null)
                {
                    _StartThread();
                }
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
            if (!_Enabled || string.IsNullOrEmpty(file) || !_References.TryGetValue(file, out var reference))
            {
                return 1f;
            }

            if (!_Verified.TryGetValue(reference, out var entry))
            {
                _Prioritize(reference);
                return 1f;
            }

            var gainDb = _TargetLoudness - entry.Loudness;
            if (gainDb > 0f)
            {
                gainDb = Math.Min(gainDb, _MaxBoost);
                if (entry.Peak > 0f)
                {
                    gainDb = Math.Max(0f, Math.Min(gainDb, (float)(-20.0 * Math.Log10(entry.Peak)) - _Headroom));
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

        private static string _GetReference(CSong song)
        {
            if (!string.IsNullOrEmpty(song.Audio) && File.Exists(song.GetMP3()))
            {
                return song.GetMP3();
            }

            if (song.HasInstrumental() && File.Exists(song.GetInstrumental()))
            {
                return song.GetInstrumental();
            }

            return null;
        }

        private static List<string> _CollectFiles()
        {
            var files = new List<string>();
            var references = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var song in CSongs.AllSongs.ToList())
            {
                var reference = _GetReference(song);
                if (reference == null)
                {
                    continue;
                }

                if (!references.ContainsKey(reference))
                {
                    files.Add(reference);
                }

                references[reference] = reference;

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

        private static void _Prune(CLoudnessDB db, List<string> files)
        {
            var known = new HashSet<string>(files, StringComparer.Ordinal);
            var songFolders = CConfig.SongFolders.ToList();

            foreach (var file in _Entries.Keys.ToList())
            {
                if (known.Contains(file))
                {
                    continue;
                }

                var songFolder = songFolders.FirstOrDefault(folder => file.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal));
                var obsolete = songFolder != null ? Directory.Exists(songFolder) : !File.Exists(file);
                if (obsolete && _Entries.TryRemove(file, out _))
                {
                    _Verified.TryRemove(file, out _);
                    _Failed.TryRemove(file, out _);
                    db.Delete(file);
                }
            }
        }

        private static bool _MustAbort()
        {
            return _Stop || _Restart || !_Enabled;
        }

        private static bool _WaitWhilePaused()
        {
            while (_Paused && !_MustAbort())
            {
                Thread.Sleep(_PauseSleepMs);
            }

            return _MustAbort();
        }

        private static bool _WaitAndCheckAbort(string file)
        {
            if (_WaitWhilePaused())
            {
                return true;
            }

            var priorityFile = Volatile.Read(ref _PriorityFile);
            return priorityFile != null && priorityFile != file;
        }

        private static void _Publish(string file, SLoudnessEntry entry)
        {
            if (entry.Failed)
            {
                _Verified.TryRemove(file, out _);
                _Failed[file] = true;
            }
            else
            {
                _Failed.TryRemove(file, out _);
                _Verified[file] = entry;
            }
        }

        private static List<string> _Verify(List<string> files)
        {
            var pending = new List<string>();
            foreach (var file in files)
            {
                if (_WaitWhilePaused())
                {
                    break;
                }

                if (_Entries.TryGetValue(file, out var entry) && _IsUpToDate(file, entry))
                {
                    _Publish(file, entry);
                }
                else
                {
                    pending.Add(file);
                }
            }

            return pending;
        }

        private static void _Analyze()
        {
            var db = _DB;
            var measured = 0;
            var stored = 0;
            try
            {
                var files = _CollectFiles();
                _Prune(db, files);
                files = _Verify(files);

                var index = 0;
                while (!_MustAbort())
                {
                    var file = Interlocked.Exchange(ref _PriorityFile, null);
                    var isPriority = file != null;
                    if (!isPriority)
                    {
                        if (index >= files.Count)
                        {
                            break;
                        }

                        file = files[index++];
                    }

                    if (_Entries.TryGetValue(file, out var cached) && _IsUpToDate(file, cached))
                    {
                        _Publish(file, cached);
                        continue;
                    }

                    var info = new FileInfo(file);
                    if (!info.Exists)
                    {
                        continue;
                    }

                    SLoudnessEntry entry;
                    var success = false;
                    var error = false;
                    var loudness = 0f;
                    var peak = 0f;
                    try
                    {
                        success = CLoudnessMeter.Measure(file, () => _WaitAndCheckAbort(file), out loudness, out peak);
                    }
                    catch (Exception e)
                    {
                        CLog.Error(e, "Error measuring loudness of {File}", CLog.Params(file));
                        error = true;
                    }

                    if (success)
                    {
                        entry = new SLoudnessEntry { FileSize = info.Length, LastWrite = info.LastWriteTimeUtc.Ticks, Loudness = loudness, Peak = peak };
                        measured++;
                    }
                    else if (!error && _WaitAndCheckAbort(file))
                    {
                        if (!isPriority)
                        {
                            index--;
                        }
                        else if (_MustAbort())
                        {
                            Interlocked.CompareExchange(ref _PriorityFile, file, null);
                        }

                        continue;
                    }
                    else
                    {
                        entry = new SLoudnessEntry { FileSize = info.Length, LastWrite = info.LastWriteTimeUtc.Ticks, Failed = true };
                    }

                    _Entries[file] = entry;
                    _Publish(file, entry);
                    db.Store(file, entry);
                    if (++stored % _CommitInterval == 0)
                    {
                        db.Commit();
                    }
                }

                db.Commit();
                if (measured > 0)
                {
                    CLog.Information("Measured loudness of {Count} files", CLog.Params(measured));
                }
            }
            catch (Exception e)
            {
                CLog.Error(e, "Error measuring song loudness");
                Volatile.Write(ref _PriorityFile, null);
            }
            finally
            {
                lock (_ThreadLock)
                {
                    _Thread = null;
                    if (!_Stop && _Enabled && (_Restart || Volatile.Read(ref _PriorityFile) != null))
                    {
                        _StartThread();
                    }
                }
            }
        }
    }
}
