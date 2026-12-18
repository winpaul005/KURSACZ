using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Concentus;

namespace PurrNet.Voice
{
    /// <summary>
    /// Makes Concentus use the native libopus PurrVoice ships. Concentus searches for the library on its own: on
    /// Windows only next to the executable and in system folders, elsewhere by bare name. A Unity player keeps
    /// plugins in <c>&lt;Game&gt;_Data/Plugins</c> (or the app bundle), so that search fails and Concentus quietly
    /// uses its managed decoder. Unity's own plugin lookup does find the library: when a call into libopus works
    /// through it, Concentus is told native libopus is available, and its own <c>DllImport("opus")</c> calls
    /// then resolve to the same library.
    /// </summary>
    internal static class OpusNativeLoader
    {
        private const BindingFlags Statics = BindingFlags.NonPublic | BindingFlags.Static;

        private static readonly object Sync = new object();
        private static bool _probed;
        private static bool _loaded;
        private static string _version;
        private static FieldInfo _concentusInitialized;
        private static FieldInfo _concentusAvailable;

        /// <summary>
        /// True when native libopus loads through Unity's plugin lookup on this platform.
        /// </summary>
        public static bool loaded
        {
            get
            {
                Prepare();
                return _loaded;
            }
        }

        /// <summary>
        /// libopus's own version string, or null when it doesn't load.
        /// </summary>
        public static string version
        {
            get
            {
                Prepare();
                return _version;
            }
        }

        /// <summary>
        /// Call before creating Opus encoders or decoders. Cheap after the first call.
        /// </summary>
        public static void Prepare()
        {
            lock (Sync)
            {
                if (!_probed)
                {
                    _probed = true;
                    _loaded = TryLoad(out _version);
                    if (_loaded)
                    {
                        // Concentus 2.2.2 keeps its "already searched" answer in these two fields.
                        _concentusInitialized = typeof(OpusCodecFactory).GetField("_nativeLibInitialized", Statics);
                        _concentusAvailable = typeof(OpusCodecFactory).GetField("_isNativeLibAvailable", Statics);
                    }
                }

                if (!_loaded || _concentusInitialized == null || _concentusAvailable == null)
                    return;

                // OpusCodecFactory.AttemptToUseNativeLibrary still decides whether native is used.
                _concentusAvailable.SetValue(null, true);
                _concentusInitialized.SetValue(null, true);
            }
        }

#if (UNITY_WEBGL || UNITY_IOS) && !UNITY_EDITOR
        // No native libopus ships for these platforms.
        private static bool TryLoad(out string libraryVersion)
        {
            libraryVersion = null;
            return false;
        }
#else
        [DllImport("opus", EntryPoint = "opus_get_version_string", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr OpusGetVersionString();

        private static bool TryLoad(out string libraryVersion)
        {
            libraryVersion = null;
            try
            {
                IntPtr text = OpusGetVersionString();
                if (text == IntPtr.Zero)
                    return false;

                libraryVersion = Marshal.PtrToStringAnsi(text);
                return true;
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (BadImageFormatException)
            {
            }

            return false;
        }
#endif
    }
}
