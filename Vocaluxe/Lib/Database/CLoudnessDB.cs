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
using Microsoft.Data.Sqlite;
using Vocaluxe.Base;
using VocaluxeLib.Log;

namespace Vocaluxe.Lib.Database
{
    public struct SLoudnessEntry
    {
        public long FileSize;
        public long LastWrite;
        public float Loudness;
        public float Peak;
        public bool Failed;
    }

    public class CLoudnessDB : CDatabaseBase
    {
        private SqliteTransaction _Transaction;

        public CLoudnessDB(string filePath) : base(filePath) { }

        public override bool Init()
        {
            lock (_Mutex)
            {
                if (!base.Init())
                {
                    return false;
                }

                if (_Version < 0)
                {
                    return _Create();
                }

                if (_Version != CSettings.DatabaseLoudnessVersion)
                {
                    return _Recreate();
                }
            }

            return true;
        }

        public override void Close()
        {
            lock (_Mutex)
            {
                _Commit();
                base.Close();
            }
        }

        public Dictionary<string, SLoudnessEntry> LoadAll()
        {
            var entries = new Dictionary<string, SLoudnessEntry>(StringComparer.Ordinal);
            lock (_Mutex)
            {
                if (_Connection == null)
                {
                    return entries;
                }

                using (var command = new SqliteCommand("SELECT Path, FileSize, LastWrite, Loudness, Peak, Failed FROM Loudness", _Connection, _Transaction))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        entries[reader.GetString(0)] = new SLoudnessEntry
                        {
                            FileSize = reader.GetInt64(1),
                            LastWrite = reader.GetInt64(2),
                            Loudness = reader.GetFloat(3),
                            Peak = reader.GetFloat(4),
                            Failed = reader.GetBoolean(5)
                        };
                    }
                }
            }

            return entries;
        }

        public void Store(string path, SLoudnessEntry entry)
        {
            lock (_Mutex)
            {
                if (_Connection == null)
                {
                    return;
                }

                if (_Transaction == null)
                {
                    _Transaction = _Connection.BeginTransaction();
                }

                using (var command = new SqliteCommand())
                {
                    command.Connection = _Connection;
                    command.Transaction = _Transaction;
                    command.CommandText = "INSERT OR REPLACE INTO Loudness (Path, FileSize, LastWrite, Loudness, Peak, Failed) VALUES (@path, @size, @lastWrite, @loudness, @peak, @failed)";
                    command.Parameters.AddWithValue("@path", path);
                    command.Parameters.AddWithValue("@size", entry.FileSize);
                    command.Parameters.AddWithValue("@lastWrite", entry.LastWrite);
                    command.Parameters.AddWithValue("@loudness", entry.Loudness);
                    command.Parameters.AddWithValue("@peak", entry.Peak);
                    command.Parameters.AddWithValue("@failed", entry.Failed);
                    command.ExecuteNonQuery();
                }
            }
        }

        public void Delete(string path)
        {
            lock (_Mutex)
            {
                if (_Connection == null)
                {
                    return;
                }

                if (_Transaction == null)
                {
                    _Transaction = _Connection.BeginTransaction();
                }

                using (var command = new SqliteCommand())
                {
                    command.Connection = _Connection;
                    command.Transaction = _Transaction;
                    command.CommandText = "DELETE FROM Loudness WHERE Path = @path";
                    command.Parameters.AddWithValue("@path", path);
                    command.ExecuteNonQuery();
                }
            }
        }

        public void Commit()
        {
            lock (_Mutex)
            {
                _Commit();
            }
        }

        private void _Commit()
        {
            if (_Transaction == null)
            {
                return;
            }

            _Transaction.Commit();
            _Transaction.Dispose();
            _Transaction = null;
        }

        private bool _Create()
        {
            try
            {
                using (var command = new SqliteCommand())
                {
                    command.Connection = _Connection;
                    command.CommandText = "CREATE TABLE IF NOT EXISTS Version (Value INTEGER NOT NULL);";
                    command.ExecuteNonQuery();

                    command.CommandText = "INSERT INTO Version (Value) VALUES(@Value)";
                    command.Parameters.AddWithValue("@Value", CSettings.DatabaseLoudnessVersion);
                    command.ExecuteNonQuery();

                    command.CommandText = "CREATE TABLE IF NOT EXISTS Loudness (Path TEXT NOT NULL PRIMARY KEY, FileSize INTEGER NOT NULL, " +
                                          "LastWrite INTEGER NOT NULL, Loudness REAL NOT NULL, Peak REAL NOT NULL, Failed INTEGER NOT NULL);";
                    command.ExecuteNonQuery();
                }
            }
            catch (Exception e)
            {
                CLog.Error(e, "Error creating Loudness DB");
                return false;
            }

            return true;
        }

        private bool _Recreate()
        {
            try
            {
                using (var command = new SqliteCommand())
                {
                    command.Connection = _Connection;
                    command.CommandText = "DROP TABLE IF EXISTS Loudness; DROP TABLE IF EXISTS Version;";
                    command.ExecuteNonQuery();
                }
            }
            catch (Exception e)
            {
                CLog.Error(e, "Error dropping old Loudness DB");
                return false;
            }

            return _Create();
        }
    }
}
