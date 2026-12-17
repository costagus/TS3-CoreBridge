using System;
using System.Collections.Generic;

namespace CoreBridge.Managed
{
    /// <summary>
    /// Public extension point for managed CoreBridge modules.
    /// </summary>
    public interface ICoreBridgeModule
    {
        string ModuleId { get; }
        string DisplayName { get; }
        void Initialize(CoreBridgeConfig config);
        void OnWorldLoaded();
        void Shutdown();
    }

    /// <summary>
    /// Lifecycle host managing registration, initialization, world load, and shutdown
    /// of ICoreBridgeModule instances with per-module fault isolation.
    /// </summary>
    public sealed class ModuleHost
    {
        private readonly List<ICoreBridgeModule> mModules;
        private readonly Dictionary<string, ICoreBridgeModule> mById;
        private readonly List<string> mErrors;
        private readonly object mSync;
        private CoreBridgeConfig mConfig;
        private bool mInitialized;
        private bool mWorldLoaded;

        public ModuleHost()
        {
            mModules = new List<ICoreBridgeModule>();
            mById = new Dictionary<string, ICoreBridgeModule>(StringComparer.OrdinalIgnoreCase);
            mErrors = new List<string>();
            mSync = new object();
            mConfig = new CoreBridgeConfig();
            mInitialized = false;
            mWorldLoaded = false;
        }

        public int ModuleCount
        {
            get
            {
                lock (mSync)
                {
                    return mModules.Count;
                }
            }
        }

        public bool IsInitialized
        {
            get
            {
                lock (mSync)
                {
                    return mInitialized;
                }
            }
        }

        public bool IsWorldLoaded
        {
            get
            {
                lock (mSync)
                {
                    return mWorldLoaded;
                }
            }
        }

        public bool RegisterModule(ICoreBridgeModule module)
        {
            if (module == null)
            {
                return false;
            }

            string id = module.ModuleId;
            if (id == null || id.Length == 0)
            {
                return false;
            }

            bool shouldInit = false;
            bool shouldNotifyWorld = false;
            CoreBridgeConfig cfg = null;

            lock (mSync)
            {
                if (mById.ContainsKey(id))
                {
                    return false;
                }

                mById.Add(id, module);
                mModules.Add(module);
                shouldInit = mInitialized;
                shouldNotifyWorld = mWorldLoaded;
                cfg = mConfig;
            }

            if (shouldInit)
            {
                SafeInitialize(module, cfg);
                if (shouldNotifyWorld)
                {
                    SafeOnWorldLoaded(module);
                }
            }

            return true;
        }

        public bool UnregisterModule(string moduleId)
        {
            if (moduleId == null || moduleId.Length == 0)
            {
                return false;
            }

            ICoreBridgeModule removed = null;
            bool wasInitialized = false;

            lock (mSync)
            {
                if (!mById.TryGetValue(moduleId, out removed))
                {
                    return false;
                }

                mById.Remove(moduleId);
                mModules.Remove(removed);
                wasInitialized = mInitialized;
            }

            if (wasInitialized && removed != null)
            {
                SafeShutdown(removed);
            }

            return true;
        }

        public ICoreBridgeModule GetModule(string moduleId)
        {
            if (moduleId == null || moduleId.Length == 0)
            {
                return null;
            }

            lock (mSync)
            {
                ICoreBridgeModule module;
                if (mById.TryGetValue(moduleId, out module))
                {
                    return module;
                }
                return null;
            }
        }

        public ICoreBridgeModule[] GetModules()
        {
            lock (mSync)
            {
                return mModules.ToArray();
            }
        }

        public void InitializeAll(CoreBridgeConfig config)
        {
            ICoreBridgeModule[] snapshot;
            CoreBridgeConfig effectiveConfig = config != null ? config : new CoreBridgeConfig();

            lock (mSync)
            {
                if (mInitialized)
                {
                    return;
                }

                mConfig = effectiveConfig;
                mInitialized = true;
                snapshot = mModules.ToArray();
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                SafeInitialize(snapshot[i], effectiveConfig);
            }
        }

        public void NotifyWorldLoaded()
        {
            ICoreBridgeModule[] snapshot;
            CoreBridgeConfig cfg;
            bool needInit = false;

            lock (mSync)
            {
                cfg = mConfig != null ? mConfig : new CoreBridgeConfig();
                if (!mInitialized)
                {
                    mConfig = cfg;
                    mInitialized = true;
                    needInit = true;
                }

                mWorldLoaded = true;
                snapshot = mModules.ToArray();
            }

            if (needInit)
            {
                for (int i = 0; i < snapshot.Length; i++)
                {
                    SafeInitialize(snapshot[i], cfg);
                }
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                SafeOnWorldLoaded(snapshot[i]);
            }
        }

        public void ShutdownAll()
        {
            ICoreBridgeModule[] snapshot;
            lock (mSync)
            {
                if (!mInitialized && !mWorldLoaded)
                {
                    return;
                }

                mWorldLoaded = false;
                mInitialized = false;
                snapshot = mModules.ToArray();
            }

            for (int i = snapshot.Length - 1; i >= 0; i--)
            {
                SafeShutdown(snapshot[i]);
            }
        }

        public string[] GetErrors()
        {
            lock (mSync)
            {
                return mErrors.ToArray();
            }
        }

        public void ClearErrors()
        {
            lock (mSync)
            {
                mErrors.Clear();
            }
        }

        private void SafeInitialize(ICoreBridgeModule module, CoreBridgeConfig config)
        {
            try
            {
                module.Initialize(config);
            }
            catch (Exception ex)
            {
                RecordError("Initialize", module, ex);
            }
        }

        private void SafeOnWorldLoaded(ICoreBridgeModule module)
        {
            try
            {
                module.OnWorldLoaded();
            }
            catch (Exception ex)
            {
                RecordError("OnWorldLoaded", module, ex);
            }
        }

        private void SafeShutdown(ICoreBridgeModule module)
        {
            try
            {
                module.Shutdown();
            }
            catch (Exception ex)
            {
                RecordError("Shutdown", module, ex);
            }
        }

        private void RecordError(string phase, ICoreBridgeModule module, Exception ex)
        {
            string moduleId = module != null ? module.ModuleId : "<null>";
            string message = ex != null ? ex.Message : "Unknown error";
            lock (mSync)
            {
                if (mErrors.Count < 128)
                {
                    mErrors.Add(phase + "[" + moduleId + "]: " + message);
                }
            }
        }
    }
}
