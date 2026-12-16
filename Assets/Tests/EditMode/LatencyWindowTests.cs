using NUnit.Framework;
using VirtualLive.Output;

namespace VirtualLive.Tests
{
    public sealed class LatencyWindowTests
    {
        [Test]
        public void Empty_HasNoStats()
        {
            var window = new LatencyWindow();
            Assert.That(window.TryGetStats(10.0, out var average, out var max, out var count), Is.False);
            Assert.That(count, Is.Zero);
            Assert.That(double.IsNaN(average) && double.IsNaN(max));
        }

        [Test]
        public void AverageAndMax_OverSamplesInWindow()
        {
            var window = new LatencyWindow(windowSeconds: 2.0);
            window.Add(10.0, 0.010);
            window.Add(10.1, 0.030);
            window.Add(10.2, 0.020);
            Assert.That(window.TryGetStats(10.2, out var average, out var max, out var count), Is.True);
            Assert.That(count, Is.EqualTo(3));
            Assert.That(average, Is.EqualTo(0.020).Within(1e-12));
            Assert.That(max, Is.EqualTo(0.030).Within(1e-12));
        }

        [Test]
        public void OldSamples_LeaveTheWindow()
        {
            var window = new LatencyWindow(windowSeconds: 1.0);
            window.Add(10.0, 0.500); // 오래된 큰 값
            window.Add(10.8, 0.010);
            window.Add(11.2, 0.020);
            Assert.That(window.TryGetStats(11.5, out var average, out var max, out var count), Is.True);
            Assert.That(count, Is.EqualTo(2));
            Assert.That(max, Is.EqualTo(0.020).Within(1e-12));
            Assert.That(average, Is.EqualTo(0.015).Within(1e-12));

            // 입력이 끊기면 창이 비고 값이 없다.
            Assert.That(window.TryGetStats(13.0, out _, out _, out count), Is.False);
            Assert.That(count, Is.Zero);
        }

        [Test]
        public void FullRing_DropsOldestSample()
        {
            var window = new LatencyWindow(windowSeconds: 100.0, capacity: 3);
            window.Add(1.0, 0.900);
            window.Add(2.0, 0.010);
            window.Add(3.0, 0.020);
            window.Add(4.0, 0.030);
            Assert.That(window.TryGetStats(4.0, out var average, out var max, out var count), Is.True);
            Assert.That(count, Is.EqualTo(3));
            Assert.That(max, Is.EqualTo(0.030).Within(1e-12));
            Assert.That(average, Is.EqualTo(0.020).Within(1e-12));
        }

        [Test]
        public void BadSamples_AreIgnored()
        {
            var window = new LatencyWindow();
            window.Add(1.0, double.NaN);
            window.Add(1.0, double.PositiveInfinity);
            window.Add(1.0, -0.001);
            window.Add(double.NaN, 0.010);
            Assert.That(window.Count, Is.Zero);
        }

        [Test]
        public void FormatMilliseconds_UsesOneDecimalAndInvariantCulture()
        {
            Assert.That(LatencyOverlay.FormatMilliseconds(0.01234), Is.EqualTo("12.3 ms"));
            Assert.That(LatencyOverlay.FormatMilliseconds(0.0), Is.EqualTo("0.0 ms"));
        }
    }
}
