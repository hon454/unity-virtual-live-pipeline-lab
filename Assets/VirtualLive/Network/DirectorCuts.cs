using System;

namespace VirtualLive.Network
{
    /// <summary>
    /// The director's side of the cut commands without the transport (ARCHITECTURE.md "역할 세션"):
    /// numbers each cut, keeps the shot that is live now, and says when to announce it again. A cut
    /// is announced at once; the live shot is announced again every <see cref="AnnounceInterval"/>
    /// seconds and whenever another client joins, so a client that came in late gets the shot that
    /// is live now and the operator knows a director is still there. Shots are plain numbers here
    /// (the stage's <c>StageShot</c>); the caller checks them. No allocation, no exceptions.
    /// </summary>
    public sealed class DirectorCutBeacon
    {
        /// <summary>Seconds between announcements of the live shot while nothing changes.</summary>
        public const double AnnounceInterval = 0.5;

        double _nextAnnounce = double.NegativeInfinity;

        /// <summary>The live shot, or -1 before the first one.</summary>
        public int Shot { get; private set; } = -1;

        /// <summary>The number of the live shot's cut: one more for every cut (starts at 1, wraps).</summary>
        public uint Sequence { get; private set; }

        /// <summary>When the live shot was cut to, on the director's <c>MotionClock</c> (seconds).</summary>
        public double CutTime { get; private set; } = double.NaN;

        /// <summary>
        /// The director cut to <paramref name="shot"/> at <paramref name="now"/>. Announce it now.
        /// Cutting to the shot that is already live is not a new cut.
        /// </summary>
        public void Cut(int shot, double now)
        {
            if (shot < 0) return;
            if (shot == Shot && Sequence != 0) return;
            Shot = shot;
            Sequence++;
            if (Sequence == 0) Sequence = 1; // 0은 "아직 컷 없음"
            CutTime = now;
            _nextAnnounce = double.NegativeInfinity;
        }

        /// <summary>Announce the live shot at the next <see cref="ShouldAnnounce"/> (another client joined).</summary>
        public void AnnounceSoon() => _nextAnnounce = double.NegativeInfinity;

        /// <summary>
        /// True when the live shot should be sent now; then the next one is due
        /// <see cref="AnnounceInterval"/> later. False before the first cut.
        /// </summary>
        public bool ShouldAnnounce(double now)
        {
            if (Sequence == 0 || now < _nextAnnounce) return false;
            _nextAnnounce = now + AnnounceInterval;
            return true;
        }
    }

    /// <summary>
    /// The operator's side of the cut commands without the transport (issue #19 decision 3 "가"):
    /// while a director is in the session only the director cuts, and when it leaves the operator
    /// cuts again. Locked when a director's cut command arrives; released when the count of other
    /// clients drops (seen within <c>RoleSession.PlayerCheckInterval</c> of a director leaving; if
    /// a director is still there its next announcement locks again) or when no command came for
    /// <see cref="DirectorTimeout"/> seconds (a
    /// director that vanished without leaving, which the cloud notices only much later). No
    /// allocation, no exceptions.
    /// </summary>
    public sealed class RemoteCutLock
    {
        /// <summary>
        /// Seconds without a command after which the director counts as gone. Four announcements
        /// (<see cref="DirectorCutBeacon.AnnounceInterval"/>) so a few slow or resent ones do not
        /// release the lock.
        /// </summary>
        public const double DirectorTimeout = 2.0;

        double _lastHeard = double.NegativeInfinity;
        int _otherPlayers;

        /// <summary>True while the director holds the cut: the operator's console does not cut.</summary>
        public bool Locked { get; private set; }

        /// <summary>The director's live shot, or -1 before the first command.</summary>
        public int Shot { get; private set; } = -1;

        /// <summary>The number of the director's last cut, 0 before the first command.</summary>
        public uint Sequence { get; private set; }

        /// <summary>When the director cut to <see cref="Shot"/>, on its <c>MotionClock</c> (seconds; same Mac, same clock).</summary>
        public double CutTime { get; private set; } = double.NaN;

        /// <summary>Commands taken.</summary>
        public int Received { get; private set; }

        /// <summary>
        /// A cut command from the director arrived at <paramref name="now"/>. Returns true when it is
        /// a new cut (a sequence not seen before), false for a repeated announcement. The caller
        /// checks that <paramref name="shot"/> is a shot it knows before calling.
        /// </summary>
        public bool Receive(int shot, uint sequence, double cutTime, double now)
        {
            Received++;
            _lastHeard = now;
            Locked = true; // 명령이 왔다는 것은 디렉터가 지금 있다는 뜻이다. 인원 수는 다음 Update에서 본다.
            var isNew = sequence != Sequence || shot != Shot;
            Shot = shot;
            Sequence = sequence;
            CutTime = cutTime;
            return isNew;
        }

        /// <summary>
        /// Brings <see cref="Locked"/> up to date with the session's other clients
        /// (<paramref name="otherPlayers"/>) at <paramref name="now"/>. Returns true when it changed.
        /// </summary>
        public bool Update(int otherPlayers, double now)
        {
            var was = Locked;
            // 인원이 늘기 전에 명령이 먼저 올 수 있다(인원은 0.5초마다 센다). 그래서 0명이라고 풀지 않고 줄 때만 푼다.
            if (otherPlayers < _otherPlayers)
            {
                // 누가 나갔다: 남은 사람이 디렉터면 다음 알림(0.5초마다)이 다시 잠근다.
                Locked = false;
                _lastHeard = double.NegativeInfinity;
            }
            else if (now - _lastHeard > DirectorTimeout)
            {
                Locked = false;
            }
            _otherPlayers = Math.Max(0, otherPlayers);
            return Locked != was;
        }

        /// <summary>Releases the lock (the session ended or failed).</summary>
        public void Release()
        {
            Locked = false;
            _lastHeard = double.NegativeInfinity;
            _otherPlayers = 0;
        }
    }
}
