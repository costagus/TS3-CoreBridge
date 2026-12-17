using System;
using Sims3.SimIFace;

namespace CoreBridge.Managed
{
    /// <summary>
    /// TuningControl instantiator and world lifecycle bootstrapper.
    /// Activated automatically on game load when paired with the _XML tuning
    /// resource setting kInstantiator = True.
    /// </summary>
    public static class CoreBridgeBootstrap
    {
        [Tunable]
        internal static bool kInstantiator = false;

        private static readonly CoreBridgeConfig sConfig = new CoreBridgeConfig();
        private static readonly ModuleHost sHost = new ModuleHost();
        private static readonly ProfilerCollector sCollector = new ProfilerCollector();
        private static readonly object sSync = new object();
        private static bool sBootstrapped = false;

        static CoreBridgeBootstrap()
        {
            try
            {
                World.OnWorldLoadFinishedEventHandler += new EventHandler(OnWorldLoadFinished);
                World.OnWorldQuitEventHandler += new EventHandler(OnWorldQuit);
                World.OnQuitAppEventHandler += new EventHandler(OnAppQuit);
            }
            catch (Exception)
            {
                // Safe fallback if initialized in an offline CLR host without World hooks.
            }

            EnsureInitialized();
        }

        public static CoreBridgeConfig Config
        {
            get { return sConfig; }
        }

        public static ModuleHost Host
        {
            get { return sHost; }
        }

        public static ProfilerCollector Collector
        {
            get { return sCollector; }
        }

        public static bool IsInitialized
        {
            get
            {
                lock (sSync)
                {
                    return sBootstrapped;
                }
            }
        }

        public static bool IsInstantiatedByTuning
        {
            get { return kInstantiator; }
        }

        public static void EnsureInitialized()
        {
            lock (sSync)
            {
                if (sBootstrapped)
                {
                    return;
                }
                sBootstrapped = true;
            }

            bool nativeProfilerEnabled;
            if (NativeBridge.TryIsProfilerEnabled(out nativeProfilerEnabled))
            {
                sConfig.ProfilerEnabled = nativeProfilerEnabled;
            }

            sHost.InitializeAll(sConfig);
        }

        public static void TriggerWorldLoadedForTest()
        {
            EnsureInitialized();
            sHost.NotifyWorldLoaded();
            sCollector.FlushToNative();
        }

        public static void Shutdown()
        {
            sCollector.FlushToNative();
            sHost.ShutdownAll();
            lock (sSync)
            {
                sBootstrapped = false;
            }
        }

        private static void OnWorldLoadFinished(object sender, EventArgs e)
        {
            EnsureInitialized();
            sHost.NotifyWorldLoaded();
            sCollector.FlushToNative();
        }

        private static void OnWorldQuit(object sender, EventArgs e)
        {
            sCollector.FlushToNative();
            sHost.ShutdownAll();
        }

        private static void OnAppQuit(object sender, EventArgs e)
        {
            Shutdown();
        }
    }
}
