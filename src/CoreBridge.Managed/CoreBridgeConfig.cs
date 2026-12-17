using System;
using System.Collections.Generic;

namespace CoreBridge.Managed
{
    /// <summary>
    /// Thread-safe typed key/value settings registry (strict CLR 2.0).
    /// </summary>
    public class ConfigRegistry
    {
        private readonly Dictionary<string, object> mValues;
        private readonly object mSync;

        public ConfigRegistry()
        {
            mValues = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            mSync = new object();
        }

        public int Count
        {
            get
            {
                lock (mSync)
                {
                    return mValues.Count;
                }
            }
        }

        public bool ContainsKey(string key)
        {
            if (key == null || key.Length == 0)
            {
                return false;
            }

            lock (mSync)
            {
                return mValues.ContainsKey(key);
            }
        }

        public bool Remove(string key)
        {
            if (key == null || key.Length == 0)
            {
                return false;
            }

            lock (mSync)
            {
                return mValues.Remove(key);
            }
        }

        public void Clear()
        {
            lock (mSync)
            {
                mValues.Clear();
            }
        }

        public string[] GetKeys()
        {
            lock (mSync)
            {
                string[] keys = new string[mValues.Count];
                mValues.Keys.CopyTo(keys, 0);
                return keys;
            }
        }

        public void SetValue(string key, object value)
        {
            if (key == null || key.Length == 0)
            {
                throw new ArgumentException("Configuration key must not be null or empty.", "key");
            }

            lock (mSync)
            {
                mValues[key] = value;
            }
        }

        public bool TryGetValue(string key, out object value)
        {
            if (key == null || key.Length == 0)
            {
                value = null;
                return false;
            }

            lock (mSync)
            {
                return mValues.TryGetValue(key, out value);
            }
        }

        public void SetString(string key, string value)
        {
            SetValue(key, value);
        }

        public bool TryGetString(string key, out string value)
        {
            object raw;
            if (!TryGetValue(key, out raw) || raw == null)
            {
                value = null;
                return false;
            }

            string str = raw as string;
            if (str != null)
            {
                value = str;
                return true;
            }

            value = raw.ToString();
            return true;
        }

        public string GetString(string key, string defaultValue)
        {
            string value;
            if (TryGetString(key, out value))
            {
                return value;
            }
            return defaultValue;
        }

        public void SetInt32(string key, int value)
        {
            SetValue(key, value);
        }

        public bool TryGetInt32(string key, out int value)
        {
            object raw;
            if (!TryGetValue(key, out raw) || raw == null)
            {
                value = 0;
                return false;
            }

            if (raw is int)
            {
                value = (int)raw;
                return true;
            }

            string s = raw as string;
            if (s != null)
            {
                return int.TryParse(s, out value);
            }

            try
            {
                value = Convert.ToInt32(raw);
                return true;
            }
            catch (Exception)
            {
                value = 0;
                return false;
            }
        }

        public int GetInt32(string key, int defaultValue)
        {
            int value;
            if (TryGetInt32(key, out value))
            {
                return value;
            }
            return defaultValue;
        }

        public void SetInt64(string key, long value)
        {
            SetValue(key, value);
        }

        public bool TryGetInt64(string key, out long value)
        {
            object raw;
            if (!TryGetValue(key, out raw) || raw == null)
            {
                value = 0L;
                return false;
            }

            if (raw is long)
            {
                value = (long)raw;
                return true;
            }

            if (raw is int)
            {
                value = (long)(int)raw;
                return true;
            }

            string s = raw as string;
            if (s != null)
            {
                return long.TryParse(s, out value);
            }

            try
            {
                value = Convert.ToInt64(raw);
                return true;
            }
            catch (Exception)
            {
                value = 0L;
                return false;
            }
        }

        public long GetInt64(string key, long defaultValue)
        {
            long value;
            if (TryGetInt64(key, out value))
            {
                return value;
            }
            return defaultValue;
        }

        public void SetBoolean(string key, bool value)
        {
            SetValue(key, value);
        }

        public bool TryGetBoolean(string key, out bool value)
        {
            object raw;
            if (!TryGetValue(key, out raw) || raw == null)
            {
                value = false;
                return false;
            }

            if (raw is bool)
            {
                value = (bool)raw;
                return true;
            }

            string s = raw as string;
            if (s != null)
            {
                return bool.TryParse(s, out value);
            }

            try
            {
                value = Convert.ToBoolean(raw);
                return true;
            }
            catch (Exception)
            {
                value = false;
                return false;
            }
        }

        public bool GetBoolean(string key, bool defaultValue)
        {
            bool value;
            if (TryGetBoolean(key, out value))
            {
                return value;
            }
            return defaultValue;
        }

        public void SetDouble(string key, double value)
        {
            SetValue(key, value);
        }

        public bool TryGetDouble(string key, out double value)
        {
            object raw;
            if (!TryGetValue(key, out raw) || raw == null)
            {
                value = 0.0;
                return false;
            }

            if (raw is double)
            {
                value = (double)raw;
                return true;
            }

            if (raw is float)
            {
                value = (double)(float)raw;
                return true;
            }

            if (raw is int)
            {
                value = (double)(int)raw;
                return true;
            }

            string s = raw as string;
            if (s != null)
            {
                return double.TryParse(s, out value);
            }

            try
            {
                value = Convert.ToDouble(raw);
                return true;
            }
            catch (Exception)
            {
                value = 0.0;
                return false;
            }
        }

        public double GetDouble(string key, double defaultValue)
        {
            double value;
            if (TryGetDouble(key, out value))
            {
                return value;
            }
            return defaultValue;
        }
    }

    /// <summary>
    /// Public configuration object passed to ICoreBridgeModule instances.
    /// </summary>
    public class CoreBridgeConfig : ConfigRegistry
    {
        public const string KeyProfilerEnabled = "profiler.enabled";
        public const string KeyFlushBatchSize = "profiler.flushBatchSize";
        public const string KeyVerboseLogging = "core.verboseLogging";

        public CoreBridgeConfig()
        {
            SetBoolean(KeyProfilerEnabled, true);
            SetInt32(KeyFlushBatchSize, 512);
            SetBoolean(KeyVerboseLogging, false);
        }

        public ConfigRegistry Registry
        {
            get { return this; }
        }

        public bool ProfilerEnabled
        {
            get { return GetBoolean(KeyProfilerEnabled, true); }
            set { SetBoolean(KeyProfilerEnabled, value); }
        }

        public int FlushBatchSize
        {
            get { return GetInt32(KeyFlushBatchSize, 512); }
            set { SetInt32(KeyFlushBatchSize, value); }
        }

        public bool VerboseLogging
        {
            get { return GetBoolean(KeyVerboseLogging, false); }
            set { SetBoolean(KeyVerboseLogging, value); }
        }
    }
}
