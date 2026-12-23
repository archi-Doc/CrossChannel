// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using CrossChannel;
using Xunit;

#pragma warning disable SA1602 // Enumeration items should be documented

namespace XUnitTest;

/// <summary>
/// The map from keys to channels behind the keyed operations: hash collisions, growth, removal, lookups without a lock, and abandoned channels.
/// </summary>
public class KeyedMapTest
{
    public enum HashKind
    {
        Sequential,
        UpperBits, // Differs only in the upper bits.
        FewValues,
        Constant, // Every key is in the same bucket.
    }

    /// <summary>
    /// A key whose hash code is chosen by the test.
    /// </summary>
    private sealed record HashKey(int Id, int Hash)
    {
        public HashKey(int id, HashKind kind)
            : this(id, kind switch { HashKind.Sequential => id, HashKind.UpperBits => id << 23, HashKind.FewValues => id % 5, _ => -1, })
        {
        }

        public override int GetHashCode() => this.Hash;
    }

    /// <summary>
    /// A key which is equal to another instance only through <see cref="IEquatable{T}"/>.
    /// </summary>
    private sealed class EquatableKey(string name) : IEquatable<EquatableKey>
    {
        private readonly string name = name;

        public bool Equals(EquatableKey? other) => this.name == other?.name;

        public override int GetHashCode() => this.name.GetHashCode();
    }

    [Theory]
    [InlineData(HashKind.Sequential)]
    [InlineData(HashKind.UpperBits)]
    [InlineData(HashKind.FewValues)]
    [InlineData(HashKind.Constant)]
    public void RandomOpensAndClosesMatchADictionary(HashKind kind)
    {
        var random = new Random(1);
        var radio = new LocalRadio();
        var keys = Enumerable.Range(0, 200).Select(x => new HashKey(x, kind)).ToArray();
        var open = new Dictionary<HashKey, (Channel<ITestService>.Link Link, Channel<ITestService> Channel)>();
        for (var step = 0; step < 4_000; step++)
        {
            var key = keys[random.Next(keys.Length)];
            if (open.Remove(key, out var x))
            {
                x.Link.Dispose();
            }
            else
            {
                var link = radio.OpenWithKey<ITestService, HashKey>(new TestService(), key)!;
                radio.TryGetChannelWithKey<ITestService, HashKey>(key, out var channel).IsTrue();
                open.Add(key, (link, channel!));
            }

            if (step % 40 == 0)
            {
                Verify();
            }
        }

        Verify();
        foreach (var x in open.Values)
        {
            x.Link.Dispose();
        }

        open.Clear();
        Verify();

        void Verify()
        {
            foreach (var key in keys)
            {
                var isOpen = open.TryGetValue(key, out var expected);
                radio.TryGetChannelWithKey<ITestService, HashKey>(key, out var channel).Is(isOpen);
                ReferenceEquals(channel, expected.Channel).IsTrue();
                radio.SendWithKey<ITestService, HashKey>(key).Double(1).Count.Is(isOpen ? 1 : 0);
            }
        }
    }

    [Theory]
    [InlineData(HashKind.Sequential)]
    [InlineData(HashKind.FewValues)]
    public async Task LookupsNeverMissAnOpenKeyWhileTheMapChanges(HashKind kind)
    {// Lookups take no lock. Meanwhile other keys are added, which grows the map, and removed, which unlinks their neighbors.
        const int churners = 2;
        var stableKeys = Enumerable.Range(0, 4).Select(x => new HashKey(x, kind)).ToArray();
        var churnKeys = Enumerable.Range(4, 400).Select(x => new HashKey(x, kind)).ToArray();

        for (var round = 0; round < 100; round++)
        {
            var radio = new LocalRadio(); // Starts with a small map again.
            var receivers = stableKeys.Select(_ => new CounterService()).ToArray();
            for (var i = 0; i < stableKeys.Length; i++)
            {
                radio.OpenWithKey<ICounterService, HashKey>(receivers[i], stableKeys[i]).IsNotNull();
            }

            var running = churners;
            var churn = Enumerable.Range(0, churners).Select(n => Task.Run(() => OpenAndClose(n), TestContext.Current.CancellationToken)).ToArray();
            var sent = 0;
            do
            {
                foreach (var key in stableKeys)
                {
                    radio.SendWithKey<ICounterService, HashKey>(key).Increment();
                }

                sent++;
            }
            while (Volatile.Read(ref running) > 0);

            await Task.WhenAll(churn);
            foreach (var x in receivers)
            {
                x.Count.Is(sent);
            }

            churnKeys.Any(x => radio.TryGetChannelWithKey<ICounterService, HashKey>(x, out _)).IsFalse();

            void OpenAndClose(int n)
            {
                try
                {
                    var links = churnKeys.Where(x => x.Id % churners == n).Select(x => radio.OpenWithKey<ICounterService, HashKey>(new CounterService(), x)!).ToArray();
                    foreach (var x in links)
                    {
                        x.Dispose();
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref running);
                }
            }
        }
    }

    [Fact]
    public void AbandonedWeakChannelsDoNotAccumulate()
    {// Nobody sends to these keys or opens them again, so nothing but the map itself can find that their receivers are gone.
        const int batchSize = 500;
        const int batches = 10;
        var radio = new LocalRadio();
        var strong = new CounterService();
        var weak = new CounterService();
        var weak2 = new CounterService();
        var strongLink = radio.OpenWithKey<ICounterService, int>(strong, -1)!;
        var weakLink = radio.OpenWithKey<ICounterService, int>(weak, -2, true)!;
        OpenTemporary(radio, -3, 1); // The first receiver of this key is collected, and the second one stays.
        var weakLink2 = radio.OpenWithKey<ICounterService, int>(weak2, -3, true)!;

        var links = new List<Channel<ICounterService>.Link>();
        for (var i = 0; i < batches; i++)
        {
            links.AddRange(OpenTemporary(radio, i * batchSize, batchSize));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        var remaining = Enumerable.Range(0, batchSize * batches).Count(x => radio.TryGetChannelWithKey<ICounterService, int>(x, out _));
        remaining.Is(x => x <= batchSize * batches / 2); // The exact number depends on the timing of the garbage collections.
        for (var key = 0; key < links.Count; key++)
        {// The links are closed when their channel leaves the map.
            links[key].IsOpen.Is(radio.TryGetChannelWithKey<ICounterService, int>(key, out _));
        }

        // The channels with a living receiver are kept.
        strongLink.IsOpen.IsTrue();
        weakLink.IsOpen.IsTrue();
        weakLink2.IsOpen.IsTrue();
        for (var key = -3; key < 0; key++)
        {
            radio.SendWithKey<ICounterService, int>(key).Increment();
        }

        strong.Count.Is(1);
        weak.Count.Is(1);
        weak2.Count.Is(1);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static Channel<ICounterService>.Link[] OpenTemporary(LocalRadio radio, int start, int count)
            => Enumerable.Range(start, count).Select(x => radio.OpenWithKey<ICounterService, int>(new CounterService(), x, true)!).ToArray();
    }

    [Fact]
    public void ClosedLinkDoesNotKeepOtherReceiversAlive()
    {// The owner may hold a closed link for long. Its channel has left the map, so it must not reference the other channels.
        var (closed, other) = Open();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        closed.IsOpen.IsFalse();
        other.TryGetTarget(out _).IsFalse();
        GC.KeepAlive(closed);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (Channel<ICounterService>.Link Closed, WeakReference<CounterService> Other) Open()
        {
            var radio = new LocalRadio();
            var closed = radio.OpenWithKey<ICounterService, int>(new CounterService(), 1)!;
            var other = new CounterService();
            radio.OpenWithKey<ICounterService, int>(other, 2).IsNotNull();
            closed.Dispose();
            return (closed, new(other));
        }
    }

    [Fact]
    public void KeysAreComparedWithTheDefaultComparer()
    {
        var radio = new LocalRadio();
        using var link = radio.OpenWithKey<ITestService, string>(new TestService(), "abc");
        radio.TryGetChannelWithKey<ITestService, string>(new string("abc".AsSpan()), out _).IsTrue(); // Another instance.
        radio.TryGetChannelWithKey<ITestService, string>("ABC", out _).IsFalse();

        using var link2 = radio.OpenWithKey<ITestService, EquatableKey>(new TestService(), new("a"));
        radio.TryGetChannelWithKey<ITestService, EquatableKey>(new("a"), out _).IsTrue();
        radio.TryGetChannelWithKey<ITestService, EquatableKey>(new("b"), out _).IsFalse();
    }

    [Fact]
    public void NullKeyIsNeverFound()
    {
        var radio = new LocalRadio();
        for (var i = 0; i < 2; i++)
        {// The map does not exist in the first iteration.
            radio.TryGetChannelWithKey<ITestService, string>(null!, out _).IsFalse();
            radio.TryGetChannelWithKey<string>(typeof(ITestService), null!, out _).IsFalse();
            radio.SendWithKey<ITestService, string>(null!).Double(1).IsEmpty.IsTrue();
            Assert.Throws<ArgumentNullException>("key", () => radio.OpenWithKey<ITestService, string>(new TestService(), null!));
            Assert.Throws<ArgumentNullException>("instance", () => radio.OpenWithKey<ITestService, string>(null!, "a"));
            radio.OpenWithKey<ITestService, string>(new TestService(), "a").IsNotNull();
        }
    }
}
