// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using CrossChannel.Internal;

namespace CrossChannel;

/// <summary>
/// Represents the non-generic base of <see cref="Channel{TService}"/>.
/// </summary>
public abstract class Channel
{
    /// <summary>
    /// The number of link changes (opens and closes) between two trim operations.
    /// </summary>
    public const int TrimThreshold = 32;

    /// <summary>
    /// The number of trim operations between two sweeps for dead weak references.
    /// </summary>
    public const int WeakReferenceCheckThreshold = 32;

    /// <summary>
    /// Gets the maximum number of links the channel can hold (<see cref="RadioServiceAttribute.MaxLinks"/>).<br/>
    /// A value of 0 or less accepts no links; the shared empty channel uses 0.
    /// </summary>
    public int MaxLinks { get; internal set; }

    /// <summary>
    /// Gets or sets the keyed map which holds this channel, or <see langword="null"/> if it is standalone or has been removed from the map.
    /// </summary>
    internal KeyedChannelMap? KeyedMap { get; set; }

    /// <summary>
    /// Gets or sets the hash code of the key of this channel in <see cref="KeyedMap"/>. Set by the map.
    /// </summary>
    internal int KeyHash { get; set; }

    /// <summary>
    /// Gets the number of the service type (<see cref="TypeIndex"/>).
    /// </summary>
    internal abstract int ServiceIndex { get; }

    /// <summary>
    /// Gets the broker of the channel. Calling a method of the broker invokes that method on every subscribed instance.
    /// </summary>
    /// <returns>The broker, which implements the service interface.</returns>
    public abstract object GetBroker();

    /// <summary>
    /// Closes all links and leaves the keyed map, if every linked instance has been collected.<br/>
    /// Called only by the map which holds this channel, with the lock held.
    /// </summary>
    internal abstract void CloseIfCollected();
}

/// <summary>
/// Delivers messages to the instances subscribed to it.<br/>
/// Instances subscribe with <see cref="Open(TService, bool)"/>, and messages are sent through <see cref="GetBroker"/>.
/// </summary>
/// <typeparam name="TService">The type of the service.</typeparam>
public sealed class Channel<TService> : Channel, IChannel<TService>
    where TService : class, IRadioService
{
    private const int InitialCapacity = 1; // The capacity of the link array is always a power of two.
    private const int MinShrinkStart = 8;

    #region Link

    /// <summary>
    /// Represents the registration of a single instance in a <see cref="Channel{TService}"/>.<br/>
    /// Disposing the link unsubscribes the instance.
    /// </summary>
    public sealed class Link : IDisposable
    {
#pragma warning disable SA1401 // Fields should be private
        internal int Index = -1; // The index in the link array, or -1 if closed. Written only under the channel lock.
#pragma warning restore SA1401 // Fields should be private

        private readonly Channel<TService> channel;
        private readonly WeakReference<TService>? weakReference;
        private readonly TService? strongReference;

        internal Link(Channel<TService> channel, TService instance, bool useWeakReference)
        {// Valid link
            this.channel = channel;
            if (useWeakReference)
            {
                this.weakReference = new(instance);
            }
            else
            {
                this.strongReference = instance;
            }
        }

        /// <summary>
        /// Gets a value indicating whether the link is still registered in the channel.<br/>
        /// A weak link whose instance has been collected stays open until the channel removes it.
        /// </summary>
        public bool IsOpen => Volatile.Read(ref this.Index) != -1;

        /// <summary>
        /// Tries to get the linked instance. Fails only when the instance was held by a weak reference and has been collected.<br/>
        /// It does not check <see cref="IsOpen"/>: a closed link still returns its instance if it is alive.
        /// </summary>
        /// <param name="instance">When this method returns, contains the linked instance, if it is still alive.</param>
        /// <returns><see langword="true"/> if the instance was retrieved; otherwise, <see langword="false"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetInstance([MaybeNullWhen(false)] out TService instance)
        {
            if (this.strongReference is not null)
            {
                instance = this.strongReference;
                return true;
            }
            else
            {
                return this.weakReference!.TryGetTarget(out instance);
            }
        }

        /// <summary>
        /// Unsubscribes the instance. Equivalent to <see cref="Dispose"/> and safe to call more than once.<br/>
        /// Closing the last link of a keyed channel removes the channel from its radio.
        /// </summary>
        public void Close()
            => this.channel.Remove(this);

        /// <summary>
        /// Unsubscribes the instance. Equivalent to <see cref="Close"/> and safe to call more than once.
        /// </summary>
        public void Dispose()
            => this.channel.Remove(this);
    }

    #endregion

    /// <summary>
    /// Gets the number of registered links, including weak links whose instances were collected but not yet removed.
    /// </summary>
    public int Count => Volatile.Read(ref this.count); // It may lead to inconsistent results between 'count' and 'links'.

    /// <inheritdoc/>
    internal override int ServiceIndex => TypeIndex.Service<TService>.Value;

    internal TService Broker { get; }

    internal Lock LockObject { get; }

    // Slots are taken in order, and closed slots are queued for reuse. So the slots from (count + closedIndex.Count) on have never been used.
    private Link?[] links = new Link?[InitialCapacity];
    private FastIntQueue? closedIndex; // Allocated when a link is closed while others remain.
    private int count;
    private int peakCount; // The largest count since the last trim (>= count).
    private uint changeCount; // The number of opens and closes.

    /// <summary>
    /// Initializes a new instance of the <see cref="Channel{TService}"/> class.<br/>
    /// The channel is standalone, independent of <see cref="Radio"/> and <see cref="LocalRadio"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The service type is not registered.</exception>
    public Channel()
        : this(null)
    {
    }

    internal Channel(KeyedChannelMap? map)
    {
        this.KeyedMap = map;
        this.LockObject = map?.LockObject ?? new Lock(); // A keyed channel shares the lock with its map (the node is added/removed while holding this lock).

        var registration = RadioServiceRegistry.GetRegistration<TService>();
        this.MaxLinks = registration.MaxLinks;
        this.Broker = (TService)registration.BrokerFactory(this);
    }

    /// <inheritdoc/>
    public Link? Open(TService instance, bool useWeakReference = false)
    {
        ArgumentNullException.ThrowIfNull(instance);
        using (this.LockObject.EnterScope())
        {
            return this.OpenInternal(instance, useWeakReference);
        }
    }

    /// <summary>
    /// Gets the shared link array and a hint of the number of links. Intended for the generated broker code.<br/>
    /// Treat the array as read-only and read each entry with <c>Volatile.Read</c>: unused slots are <see langword="null"/>,
    /// and links may be added or closed concurrently, so check <see cref="Link.IsOpen"/>.
    /// CountHint is only an allocation hint, not a snapshot or an iteration limit.
    /// </summary>
    /// <returns>The shared link array and an approximate link count.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (Link?[] Links, int CountHint) DangerousGetLinks()
    {// no lock, safe for iterate
        // The array and count are separate observations. Concurrent mutation can make the hint
        // either too small or too large; it is only an initial allocation size for brokers.
        var links = Volatile.Read(ref this.links);
        var countHint = Volatile.Read(ref this.count);
        return (links, countHint);
    }

    /// <inheritdoc/>
    public override TService GetBroker() => this.Broker;

    /// <summary>
    /// Registers the instance. <see cref="LockObject"/> must be held by the caller.<br/>
    /// A keyed channel shares the lock with its map, so the caller can add the node and the link atomically.
    /// </summary>
    /// <param name="instance">The instance to register, which the caller has checked for null.</param>
    /// <param name="useWeakReference">Indicates whether to use a weak reference for the instance.</param>
    /// <returns>The link, or <see langword="null"/> if the channel is full.</returns>
    internal Link? OpenInternal(TService instance, bool useWeakReference)
    {// using (this.LockObject.EnterScope()) is required
        if (this.count >= this.MaxLinks)
        {
            this.RemoveDeadLinks();
            if (this.count >= this.MaxLinks)
            {// Invalid link
                return default; // new(this);
            }
        }

        if (useWeakReference && this.KeyedMap is not null)
        {
            this.KeyedMap.HasWeakLinks = true;
        }

        var link = new Link(this, instance, useWeakReference);
        this.AddLink(link);
        this.TrimPeriodically();
        GC.KeepAlive(instance); // Otherwise the trim could already close a weak link.

        return link;
    }

    /// <inheritdoc/>
    internal override void CloseIfCollected()
    {// using (this.LockObject.EnterScope()) is required
        foreach (var link in this.links)
        {
            if (link is not null && link.TryGetInstance(out _))
            {
                return;
            }
        }

        this.RemoveDeadLinks();
        this.KeyedMap!.Remove(this);
    }

    private void Remove(Link link)
    {
        using (this.LockObject.EnterScope())
        {
            if (link.Index == -1)
            {
                return;
            }

            this.RemoveLink(link); // link.Index is set to -1
            this.TrimPeriodically();
            if (this.count == 0)
            {
                this.KeyedMap?.Remove(this);
            }
        }
    }

    /// <summary>
    /// Trims the list once every <see cref="Channel.TrimThreshold"/> link changes.<br/>
    /// Closing counts as well as opening: sending scans the whole array, so a channel whose links were
    /// mostly closed must not keep its peak capacity until enough new links are opened.
    /// </summary>
    private void TrimPeriodically()
    {// using (this.LockObject.EnterScope()) is required
        if (++this.changeCount % TrimThreshold != 0)
        {
            return;
        }

        if (this.changeCount % (TrimThreshold * WeakReferenceCheckThreshold) == 0)
        {
            this.RemoveDeadLinks();
        }

        this.TryTrim();
    }

    private void RemoveDeadLinks()
    {
        foreach (var link in this.links)
        {
            if (link is not null && !link.TryGetInstance(out _))
            {
                this.RemoveLink(link);
            }
        }
    }

    private void AddLink(Link link)
    {
        if (this.count >= this.peakCount)
        {
            this.peakCount = this.count + 1;
        }

        if (this.count == this.links.Length)
        {// Resize
            var newLinks = new Link?[this.count * 2];
            Array.Copy(this.links, newLinks, this.count);
            this.closedIndex = null; // Empty, and too small for the new array.
            Volatile.Write(ref this.links, newLinks);
        }

        var index = this.count + (this.closedIndex?.Count ?? 0);
        if (index == this.links.Length)
        {// Every slot has been used.
            index = this.closedIndex!.Dequeue();
        }

        link.Index = index;
        this.links[index] = link; // Storing a reference publishes the contents of the link as well (.NET memory model).
        Volatile.Write(ref this.count, this.count + 1);
    }

    private void RemoveLink(Link link)
    {// The caller guarantees that the link is in the array (link.Index != -1).
        var index = link.Index;
        Debug.Assert(this.links[index] == link, "The link must be stored at its index.");

        if (this.count == 1)
        {// This is the last link, so start over from the first slot.
            this.closedIndex?.Clear();
        }
        else
        {// The allocation comes first, so that a failure leaves the channel unchanged.
            this.closedIndex ??= new(this.links.Length);
            this.closedIndex.Enqueue(index);
        }

        this.links[index] = null;
        Volatile.Write(ref link.Index, -1);
        Volatile.Write(ref this.count, this.count - 1);
    }

    /// <summary>
    /// Shrinks the link array when there are too many unused slots.<br/>
    /// The array is sized for the largest count since the previous trim, not just the current count,
    /// so that an array whose links are repeatedly opened and closed does not shrink only to grow again.
    /// </summary>
    private void TryTrim()
    {
        var size = this.peakCount;
        this.peakCount = this.count;
        Debug.Assert(size > 0, "A trim follows an addition or a removal, so the peak count is positive.");

        if (this.links.Length <= MinShrinkStart || size * 2 >= this.links.Length)
        {
            return;
        }

        var newLinks = new Link?[BitOperations.RoundUpToPowerOf2((uint)size + 1)];
        var index = 0;
        foreach (var link in this.links)
        {// The old array is not cleared, since it may be being enumerated by other threads (send).
            if (link is not null)
            {
                newLinks[index] = link;
                link.Index = index++;
            }
        }

        this.closedIndex = null;
        Volatile.Write(ref this.links, newLinks);
    }
}
