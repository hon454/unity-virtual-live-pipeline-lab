using VirtualLive.Input;

namespace VirtualLive.Network
{
    /// <summary>
    /// The director stage's motion input: a <see cref="RemotePoseMotionSource"/> whose ID names the
    /// operator's input, <c>remote:&lt;operator source ID&gt;</c> (<c>remote</c> before the first
    /// packet), so the console's input section shows what the operator is streaming. The ID string
    /// is made only when the operator's input changes; frames read carry the same ID. Read on the
    /// main thread; packets go into <see cref="Buffer"/> from any thread.
    /// </summary>
    public sealed class RemoteStageInput : IMotionSource
    {
        public const string Prefix = RemotePoseMotionSource.DefaultSourceId;

        string _operatorId;
        string _id = Prefix;

        public RemoteStageInput(RemotePoseMotionSource buffer = null)
        {
            Buffer = buffer ?? new RemotePoseMotionSource();
        }

        /// <summary>The jitter buffer the received packets go into (<see cref="RemotePoseMotionSource.Push"/>).</summary>
        public RemotePoseMotionSource Buffer { get; }

        public string SourceId
        {
            get
            {
                var op = Buffer.OperatorSourceId;
                if (!ReferenceEquals(op, _operatorId))
                {
                    _operatorId = op;
                    _id = string.IsNullOrEmpty(op) ? Prefix : Prefix + ":" + op;
                }
                return _id;
            }
        }

        public MotionSourceStatus Status => Buffer.Status;

        public bool TryReadLatest(MotionFrame destination)
        {
            if (!Buffer.TryReadLatest(destination)) return false;
            destination.SourceId = SourceId;
            return true;
        }

        public void Dispose() => Buffer.Dispose();
    }
}
