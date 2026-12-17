using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using VirtualLive.Input.Vmc;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    /// <summary>OSC 1.0 writing and reading for the VMC adapter (#158).</summary>
    public class VmcOscTests
    {
        /// <summary>Records what <see cref="VmcOsc.ReadPacket{THandler}"/> handed over.</summary>
        sealed class Recorder : IOscMessageHandler
        {
            public readonly List<string> Messages = new List<string>();

            public void OnMessage(in OscMessage message)
            {
                var text = new StringBuilder(Encoding.UTF8.GetString(message.Address.ToArray()));
                for (var k = 0; k < message.ArgumentCount; k++)
                {
                    text.Append(' ');
                    if (message.TryGetFloat(k, out var f)) text.Append(f.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                    else if (message.TryGetInt(k, out var i)) text.Append(i);
                    else if (message.TryGetString(k, out var s)) text.Append('"').Append(Encoding.UTF8.GetString(s.ToArray())).Append('"');
                    else text.Append('?').Append((char)message.TypeTags[k]);
                }
                Messages.Add(text.ToString());
            }
        }

        /// <summary>A counting handler that does not allocate.</summary>
        sealed class Counter : IOscMessageHandler
        {
            public int Count;
            public void OnMessage(in OscMessage message) => Count++;
        }

        static List<string> Read(byte[] packet, out int count)
        {
            var recorder = new Recorder();
            count = VmcOsc.ReadPacket(packet, recorder);
            Assert.That(count, Is.EqualTo(recorder.Messages.Count));
            return recorder.Messages;
        }

        static byte[] Message(string address, string tags, params object[] args)
        {
            var writer = new OscWriter(1024);
            writer.BeginMessage(address, tags);
            WriteArgs(writer, args);
            writer.EndMessage();
            return writer.ToArray();
        }

        static void WriteArgs(OscWriter writer, object[] args)
        {
            foreach (var arg in args)
            {
                switch (arg)
                {
                    case int i: writer.Int(i); break;
                    case float f: writer.Float(f); break;
                    case string s: writer.String(s); break;
                    default: throw new ArgumentException(arg.GetType().Name);
                }
            }
        }

        static byte[] BonePos(string name) =>
            Message("/VMC/Ext/Bone/Pos", "sfffffff", name, 0.1f, 0.2f, 0.3f, 0f, 0f, 0f, 1f);

        // ---- writing matches the Python sender ----

        [Test]
        public void Writer_MessageBytes_MatchOscPadding()
        {
            // Same bytes as Tools/vmc_osc.py encode_message("/VMC/Ext/OK", 1).
            var bytes = Message("/VMC/Ext/OK", "i", 1);
            var expected = new List<byte>();
            expected.AddRange(Encoding.ASCII.GetBytes("/VMC/Ext/OK\0"));
            expected.AddRange(Encoding.ASCII.GetBytes(",i\0\0"));
            expected.AddRange(new byte[] { 0, 0, 0, 1 });
            Assert.That(bytes, Is.EqualTo(expected.ToArray()));

            // A string whose length is a multiple of 4 still gets 4 NULs.
            var root = Message("/a", "s", "root");
            Assert.That(root.Length, Is.EqualTo(4 + 4 + 8));
            Assert.That(root.AsSpan(8, 8).ToArray(), Is.EqualTo(Encoding.ASCII.GetBytes("root\0\0\0\0")));
        }

        [Test]
        public void Writer_Bundle_ReadsBackInOrder()
        {
            var writer = new OscWriter();
            writer.BeginBundle();
            writer.BeginMessage("/VMC/Ext/OK", "i");
            writer.Int(1);
            writer.EndMessage();
            writer.BeginMessage("/VMC/Ext/Bone/Pos", "sfffffff");
            writer.String("LeftHand");
            foreach (var v in new[] { 0.25f, -1f, 2.5f, 0f, 0.5f, -0.5f, 0.75f }) writer.Float(v);
            writer.EndMessage();
            writer.BeginBundle();
            writer.BeginMessage("/inner", "");
            writer.EndMessage();
            writer.EndBundle();
            writer.EndBundle();

            var bytes = writer.ToArray();
            Assert.That(bytes.AsSpan(0, 8).ToArray(), Is.EqualTo(Encoding.ASCII.GetBytes("#bundle\0")));
            Assert.That(BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(8, 8)), Is.EqualTo(1UL));

            var messages = Read(bytes, out var count);
            Assert.That(count, Is.EqualTo(3));
            Assert.That(messages[0], Is.EqualTo("/VMC/Ext/OK 1"));
            Assert.That(messages[1], Is.EqualTo("/VMC/Ext/Bone/Pos \"LeftHand\" 0.25 -1 2.5 0 0.5 -0.5 0.75"));
            Assert.That(messages[2], Is.EqualTo("/inner"));
        }

        [Test]
        public void Writer_Misuse_Throws()
        {
            var writer = new OscWriter(32);
            Assert.Throws<InvalidOperationException>(() => writer.EndMessage());
            Assert.Throws<InvalidOperationException>(() => writer.EndBundle());
            writer.BeginMessage("/a", "s");
            Assert.Throws<InvalidOperationException>(() => writer.String(new string('x', 40)));
        }

        [Test]
        public void Reader_PythonFixtureBundles_AreRead()
        {
            var bundle0 = System.IO.File.ReadAllBytes(System.IO.Path.Combine(VmcPoseStateTests.FixtureDir, "vmc_cross_bundle_0.bytes"));
            var bundle1 = System.IO.File.ReadAllBytes(System.IO.Path.Combine(VmcPoseStateTests.FixtureDir, "vmc_cross_bundle_1.bytes"));
            var first = Read(bundle0, out var count0);
            Assert.That(count0, Is.EqualTo(3 + 17));
            Assert.That(first[0], Is.EqualTo("/VMC/Ext/OK 1"));
            Assert.That(first[1], Is.EqualTo("/VMC/Ext/T 4"));
            Assert.That(first[2], Does.StartWith("/VMC/Ext/Root/Pos \"root\" 0 0 0 0 0 0 1"));
            Assert.That(first[3], Does.StartWith("/VMC/Ext/Bone/Pos \"Hips\" "));
            Read(bundle1, out var count1);
            Assert.That(count1, Is.EqualTo(4));
        }

        [Test]
        public void Reader_MessageArguments_TypedAccess()
        {
            Assert.That(VmcOsc.TryReadMessage(Message("/x", "isf", 7, "ab", 1.5f), out var m), Is.True);
            Assert.That(m.ArgumentCount, Is.EqualTo(3));
            Assert.That(m.TryGetInt(0, out var i) && i == 7, Is.True);
            Assert.That(m.TryGetString(1, out var s) && Encoding.ASCII.GetString(s.ToArray()) == "ab", Is.True);
            Assert.That(m.TryGetFloat(2, out var f) && f == 1.5f, Is.True);
            Assert.That(m.TryGetFloat(0, out _), Is.False, "wrong type");
            Assert.That(m.TryGetFloat(3, out _), Is.False, "past the end");
            Assert.That(m.TryGetFloat(-1, out _), Is.False);
        }

        [Test]
        public void Reader_OtherKnownTags_AreSkippedOver()
        {
            // h (8), b (blob, padded), T (no data), then f: the f must still read right.
            var bytes = new List<byte>();
            bytes.AddRange(Encoding.ASCII.GetBytes("/x\0\0"));
            bytes.AddRange(Encoding.ASCII.GetBytes(",hbTf\0\0\0"));
            bytes.AddRange(new byte[8]);
            bytes.AddRange(new byte[] { 0, 0, 0, 3, 9, 9, 9, 0 });
            bytes.AddRange(new byte[] { 0x3f, 0xc0, 0, 0 });
            Assert.That(VmcOsc.TryReadMessage(bytes.ToArray(), out var m), Is.True);
            Assert.That(m.TryGetFloat(3, out var f), Is.True);
            Assert.That(f, Is.EqualTo(1.5f));
        }

        // ---- broken input is dropped without throwing ----

        static byte[] Patch(byte[] source, int offset, byte value)
        {
            var copy = (byte[])source.Clone();
            copy[offset] = value;
            return copy;
        }

        static readonly object[] BadMessages =
        {
            new object[] { "cut by one byte", (Func<byte[], byte[]>)(m => m.AsSpan(0, m.Length - 1).ToArray()) },
            new object[] { "cut by four bytes", (Func<byte[], byte[]>)(m => m.AsSpan(0, m.Length - 4).ToArray()) },
            new object[] { "extra bytes", (Func<byte[], byte[]>)(m => Concat(m, new byte[4])) },
            new object[] { "address padding not NUL", (Func<byte[], byte[]>)(m => Patch(m, 19, (byte)'x')) },
            new object[] { "address without NUL", (Func<byte[], byte[]>)(m => Encoding.ASCII.GetBytes("/VMC")) },
            new object[] { "address not starting with /", (Func<byte[], byte[]>)(m => Patch(m, 0, (byte)'V')) },
            new object[] { "type tags not starting with comma", (Func<byte[], byte[]>)(m => Patch(m, 20, (byte)'s')) },
            new object[] { "unknown type tag", (Func<byte[], byte[]>)(m => Patch(m, 21, (byte)'z')) },
            new object[] { "tags say more than the data", (Func<byte[], byte[]>)(m => Patch(m, 29, (byte)'f')) },
            new object[] { "string argument without padding NUL", (Func<byte[], byte[]>)(m => Patch(m, 37, (byte)'x')) },
            new object[] { "empty", (Func<byte[], byte[]>)(m => Array.Empty<byte>()) },
        };

        [TestCaseSource(nameof(BadMessages))]
        public void BrokenMessage_IsDropped(string label, Func<byte[], byte[]> corrupt)
        {
            var good = BonePos("Head"); // "/VMC/Ext/Bone/Pos\0\0\0" (20) ",sfffffff\0\0\0" (12) "Head\0\0\0\0" (8) 7 floats
            Assert.That(good.Length, Is.EqualTo(20 + 12 + 8 + 28));
            Assert.That(VmcOsc.TryReadMessage(good, out _), Is.True);
            var bad = corrupt(good);
            Assert.DoesNotThrow(() => Assert.That(VmcOsc.TryReadMessage(bad, out _), Is.False, label));
            Assert.That(VmcOsc.ReadPacket(bad, new Counter()), Is.EqualTo(0), label);
        }

        [Test]
        public void BrokenMessageInBundle_IsDroppedAndOthersKept()
        {
            var bad = Patch(BonePos("Head"), 21, (byte)'z');
            var packet = Bundle(BonePos("Hips"), bad, BonePos("Neck"));
            var messages = Read(packet, out var count);
            Assert.That(count, Is.EqualTo(2));
            Assert.That(messages[0], Does.Contain("Hips"));
            Assert.That(messages[1], Does.Contain("Neck"));
        }

        static readonly object[] BadBundles =
        {
            new object[] { "element size past the end", (Func<byte[], byte[]>)(b => SetInt(b, 16, b.Length)), 0 },
            new object[] { "element size not a multiple of 4", (Func<byte[], byte[]>)(b => SetInt(b, 16, 66)), 0 },
            new object[] { "element size zero", (Func<byte[], byte[]>)(b => SetInt(b, 16, 0)), 0 },
            new object[] { "element size negative", (Func<byte[], byte[]>)(b => SetInt(b, 16, -4)), 0 },
            new object[] { "cut inside the second element", (Func<byte[], byte[]>)(b => b.AsSpan(0, b.Length - 8).ToArray()), 1 },
            new object[] { "two stray bytes after the last element", (Func<byte[], byte[]>)(b => Concat(b, new byte[2])), 2 },
            new object[] { "wrong bundle tag", (Func<byte[], byte[]>)(b => Patch(b, 1, (byte)'B')), 0 },
            new object[] { "header only, cut", (Func<byte[], byte[]>)(b => b.AsSpan(0, 12).ToArray()), 0 },
        };

        [TestCaseSource(nameof(BadBundles))]
        public void BrokenBundle_StopsWithoutThrowing(string label, Func<byte[], byte[]> corrupt, int expectedMessages)
        {
            var good = Bundle(BonePos("Hips"), BonePos("Neck"));
            Assert.That(VmcOsc.ReadPacket(good, new Counter()), Is.EqualTo(2));
            var count = -1;
            Assert.DoesNotThrow(() => count = VmcOsc.ReadPacket(corrupt(good), new Counter()), label);
            Assert.That(count, Is.EqualTo(expectedMessages), label);
        }

        [Test]
        public void NestedBundles_AreReadUpToTheDepthLimit()
        {
            Assert.That(VmcOsc.ReadPacket(Nested(VmcOsc.MaxBundleDepth), new Counter()), Is.EqualTo(1));
            Assert.That(VmcOsc.ReadPacket(Nested(VmcOsc.MaxBundleDepth + 1), new Counter()), Is.EqualTo(0));
            // A too-deep bundle next to a normal message: only the deep part is dropped.
            var mixed = Bundle(BonePos("Hips"), Nested(VmcOsc.MaxBundleDepth));
            Assert.That(VmcOsc.ReadPacket(mixed, new Counter()), Is.EqualTo(1));
            Assert.DoesNotThrow(() => VmcOsc.ReadPacket(Nested(200), new Counter()));
        }

        [Test]
        public void ReadPacket_DoesNotAllocate()
        {
            var packet = Bundle(BonePos("Hips"), BonePos("Neck"), Nested(3));
            var counter = new Counter();
            VmcOsc.ReadPacket(packet, counter);
            Assert.That(() => { VmcOsc.ReadPacket(packet, counter); }, AllocIs.Not.AllocatingGCMemory());
            var broken = Patch(packet, 21 + 20, (byte)'z');
            Assert.That(() => { VmcOsc.ReadPacket(broken, counter); }, AllocIs.Not.AllocatingGCMemory());
        }

        // ---- helpers ----

        /// <summary>A bundle of the given elements, built by hand (not with the writer under test).</summary>
        static byte[] Bundle(params byte[][] elements)
        {
            var bytes = new List<byte>(Encoding.ASCII.GetBytes("#bundle\0"));
            bytes.AddRange(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 });
            foreach (var e in elements)
            {
                var size = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(size, e.Length);
                bytes.AddRange(size);
                bytes.AddRange(e);
            }
            return bytes.ToArray();
        }

        /// <summary>One Hips message inside <paramref name="depth"/> nested bundles.</summary>
        static byte[] Nested(int depth)
        {
            var packet = BonePos("Hips");
            for (var d = 0; d < depth; d++) packet = Bundle(packet);
            return packet;
        }

        static byte[] SetInt(byte[] source, int offset, int value)
        {
            var copy = (byte[])source.Clone();
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(offset, 4), value);
            return copy;
        }

        static byte[] Concat(byte[] a, byte[] b)
        {
            var result = new byte[a.Length + b.Length];
            a.CopyTo(result, 0);
            b.CopyTo(result, a.Length);
            return result;
        }
    }
}
