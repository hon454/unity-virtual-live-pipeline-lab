using System;
using System.IO;
using System.Text;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Output;
using VirtualLive.Retarget;

namespace VirtualLive.Network.Roles
{
    /// <summary>
    /// The director's <see cref="NetCheckLog"/> on its stage (issue #189): every Unity frame, after
    /// the retargeter read the jitter buffer, hands the log the buffer and the stage output's latency
    /// samples (operator t1 → remote t4). Made by <see cref="RoleSession.Attach"/> when the request
    /// names a net log (<c>--net-log PATH</c>). A file that cannot be opened is logged and the stage
    /// runs on without it. Uses no Fusion type; it lives here because only the role session makes it.
    /// </summary>
    [DefaultExecutionOrder(HumanoidRetargeter.ExecutionOrder + 20)]
    public sealed class NetCheckRecorder : MonoBehaviour
    {
        NetCheckLog _log;
        RemotePoseMotionSource _source;
        StageOutput _output;

        /// <summary>The CSV file's full path.</summary>
        public string FilePath { get; private set; }

        /// <summary>The log, or null after <see cref="Close"/>.</summary>
        public NetCheckLog Log => _log;

        /// <summary>
        /// Opens <paramref name="path"/> (created or replaced, folders made) and starts writing a row
        /// every <paramref name="windowSeconds"/>. Returns null, with a warning, when it cannot.
        /// </summary>
        public static NetCheckRecorder Create(GameObject host, RemotePoseMotionSource source, string path,
                                              double windowSeconds = NetCheckLog.DefaultWindowSeconds)
        {
            if (host == null || source == null || string.IsNullOrWhiteSpace(path)) return null;
            string full;
            StreamWriter writer;
            try
            {
                full = Path.GetFullPath(path);
                var directory = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                writer = new StreamWriter(full, false, new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[NetCheck] cannot open the net log '{path}': {e.Message}; running without it");
                return null;
            }
            var recorder = host.AddComponent<NetCheckRecorder>();
            recorder._source = source;
            recorder._log = new NetCheckLog(writer, windowSeconds);
            recorder.FilePath = full;
            Debug.Log($"[NetCheck] writing the remote numbers every {windowSeconds:0.###} s to {full}");
            return recorder;
        }

        void Update()
        {
            if (_log == null) return;
            if (_output == null) TryGetComponent(out _output);
            var count = _output != null ? _output.SampleCount : 0;
            var latency = _output != null ? _output.LastLatency : double.NaN;
            _log.Frame(MotionClock.Seconds, _source, count, latency);
        }

        /// <summary>Writes the partial window and closes the file. Safe to call more than once.</summary>
        public void Close()
        {
            var log = _log;
            if (log == null) return;
            _log = null;
            log.Flush(MotionClock.Seconds, _source);
            log.Dispose();
        }

        void OnDestroy() => Close();
    }
}
