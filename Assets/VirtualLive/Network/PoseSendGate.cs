using System;
using VirtualLive.Input;

namespace VirtualLive.Network
{
    /// <summary>
    /// The operator's side of the pose stream without the transport (ARCHITECTURE.md "역할 세션"):
    /// decides which applied frames become pose packets and writes them. One packet per Unity
    /// frame in which the retargeter applied a new frame (issue #19 decision 2), never a frame
    /// cleanup filled in (ADR-0004), numbered by its own send counter. Writes into the caller's
    /// buffer without allocating and never throws because of the frame (invariant 5).
    /// </summary>
    public sealed class PoseSendGate
    {
        int _lastAppliedFrame = int.MinValue;

        /// <summary>Sequence the next written packet carries (starts at 0, wraps).</summary>
        public uint NextSequence { get; private set; }

        /// <summary>Packets written.</summary>
        public int Written { get; private set; }

        /// <summary>Applied frames not sent because cleanup filled them in.</summary>
        public int SkippedFilled { get; private set; }

        /// <summary>Applied frames the codec refused (a source ID it cannot carry).</summary>
        public int Refused { get; private set; }

        /// <summary>
        /// Writes the packet for <paramref name="applied"/> when <paramref name="appliedUnityFrame"/>
        /// (the Unity frame the retargeter applied it in) is new and the frame is not filled.
        /// <paramref name="status"/> is the operator's input source state. Returns false and writes
        /// nothing otherwise: no new frame, a filled frame, or a frame the codec refuses.
        /// </summary>
        public bool TryWrite(MotionFrame applied, int appliedUnityFrame, MotionSourceStatus status, Span<byte> destination, out int length)
        {
            length = 0;
            if (applied == null || appliedUnityFrame < 0 || appliedUnityFrame == _lastAppliedFrame) return false;
            _lastAppliedFrame = appliedUnityFrame;
            if (applied.IsFilled)
            {
                SkippedFilled++;
                return false;
            }
            if (!PosePacketCodec.TryWrite(applied, NextSequence, status, destination, out length))
            {
                length = 0;
                Refused++;
                return false;
            }
            NextSequence++;
            Written++;
            return true;
        }
    }
}
