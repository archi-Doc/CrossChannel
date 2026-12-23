// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

#pragma warning disable SA1401 // Fields should be private
#pragma warning disable SA1402 // File may only contain a single type

using System.Diagnostics;
using System.Numerics;
using System.Threading;

namespace CrossChannel.Internal;

/// <summary>
/// The part of <see cref="KeyedChannelMap{TKey}"/> which does not depend on the key type, used by the channels in the map.
/// </summary>
internal abstract class KeyedChannelMap
{
    /// <summary>
    /// Gets the lock which protects both the map and the channels in it, so that a channel and its links are added and removed atomically.
    /// </summary>
    public Lock LockObject { get; } = new();

    /// <summary>
    /// Gets or sets a value indicating whether a channel of this map has ever held a weak link.<br/>
    /// Otherwise no receiver can be collected, so the map does not need to look for abandoned channels.
    /// </summary>
    public bool HasWeakLinks { get; set; }

    /// <summary>
    /// Removes the channel. <see cref="LockObject"/> must be held by the caller.
    /// </summary>
    /// <param name="channel">The channel, which must be in this map.</param>
    public abstract void Remove(Channel channel);
}

/// <summary>
/// A hashtable from the keys of a service type to their channels, which is lock-free for readers and locked for writers.<br/>
/// A removed node keeps its <c>Next</c>, so a reader standing on it still reaches the rest of the bucket.
/// </summary>
/// <typeparam name="TKey">The type of the key.</typeparam>
internal sealed class KeyedChannelMap<TKey> : KeyedChannelMap
    where TKey : notnull
{
    private const int InitialCapacity = 4; // The capacity is always a power of two.

    private Node?[] buckets = new Node?[InitialCapacity];
    private int count; // only use in writer lock

    private sealed class Node
    {
        public Node(TKey key, int hash, Channel channel, Node? next)
        {
            this.Key = key;
            this.Hash = hash;
            this.Channel = channel;
            this.Next = next;
        }

        internal readonly TKey Key;
        internal readonly Channel Channel;
        internal readonly int Hash;
        internal Node? Next;
    }

    /// <summary>
    /// Finds the channel associated with the key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The channel, or <see langword="null"/> if it is not found.</returns>
    public Channel? Find(TKey key)
        => key is null ? null : this.Find(key, key.GetHashCode()); // 'notnull' does not reject null at runtime.

    /// <summary>
    /// Finds the channel associated with the key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="hash">The hash code of the key.</param>
    /// <returns>The channel, or <see langword="null"/> if it is not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Channel? Find(TKey key, int hash)
    {
        var table = Volatile.Read(ref this.buckets);
        var node = Volatile.Read(in table[GetIndex(hash, table.Length)]);
        while (node is not null)
        {
            if (node.Hash == hash && EqualityComparer<TKey>.Default.Equals(node.Key, key))
            {
                return node.Channel;
            }

            node = Volatile.Read(ref node.Next);
        }

        return null;
    }

    /// <summary>
    /// Adds the channel. Readers find it from now on, so it must already have a link.<br/>
    /// <see cref="KeyedChannelMap.LockObject"/> must be held by the caller, and the key must not be in the map.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="hash">The hash code of the key.</param>
    /// <param name="channel">The channel to add, which was created for this map.</param>
    public void Add(TKey key, int hash, Channel channel)
    {
        if (this.count == this.buckets.Length)
        {
            if (this.HasWeakLinks)
            {
                this.CloseCollectedChannels();
            }

            if (this.count > this.buckets.Length / 2)
            {
                this.Grow();
            }
        }

        channel.KeyHash = hash;
        ref var bucket = ref this.buckets[GetIndex(hash, this.buckets.Length)];
        Volatile.Write(ref bucket, new Node(key, hash, channel, bucket));
        this.count++;
    }

    /// <inheritdoc/>
    public override void Remove(Channel channel)
    {
        Debug.Assert(channel.KeyedMap == this, "The channel must be in this map.");
        ref var next = ref this.buckets[GetIndex(channel.KeyHash, this.buckets.Length)];
        while (next!.Channel != channel)
        {
            next = ref next.Next;
        }

        Volatile.Write(ref next, next.Next);
        this.count--;
        channel.KeyedMap = null;
    }

    /// <summary>
    /// Gets the index of the bucket (Fibonacci hashing).<br/>
    /// The hash codes of many key types (flags, aligned addresses, ticks) differ mainly in their upper bits, which a mask would ignore.
    /// </summary>
    /// <param name="hash">The hash code of the key.</param>
    /// <param name="length">The number of buckets.</param>
    /// <returns>The index of the bucket.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetIndex(int hash, int length)
        => (int)(((uint)hash * 0x9E3779B9u) >> (BitOperations.LeadingZeroCount((uint)length) + 1));

    /// <summary>
    /// Removes the channels whose instances have all been collected.<br/>
    /// Nothing else removes them unless their key is used again, so without this the map would keep growing
    /// when weak references are opened with ever new keys. Calling it only when the map is full keeps the cost amortized.
    /// </summary>
    private void CloseCollectedChannels()
    {
        foreach (var bucket in this.buckets)
        {
            for (var node = bucket; node is not null; node = node.Next)
            {
                node.Channel.CloseIfCollected();
            }
        }
    }

    private void Grow()
    {
        // The nodes are copied, so that relinking them does not disturb the readers which are still walking the current table.
        var table = new Node?[this.buckets.Length * 2];
        foreach (var bucket in this.buckets)
        {
            for (var node = bucket; node is not null; node = node.Next)
            {
                ref var newBucket = ref table[GetIndex(node.Hash, table.Length)];
                newBucket = new Node(node.Key, node.Hash, node.Channel, newBucket);
            }
        }

        Volatile.Write(ref this.buckets, table);
    }
}
