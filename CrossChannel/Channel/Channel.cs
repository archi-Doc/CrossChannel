// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using CrossChannel.Internal;

namespace CrossChannel;

/// <summary>
/// The non-generic base class of <see cref="Channel{TService}"/>, for code which knows the service interface only as a <see cref="Type"/>.
/// </summary>
/// <remarks>
/// It cannot be derived from outside this library.
/// </remarks>
public abstract class Channel
{
    /// <summary>
    /// The number of subscription changes between two clean-ups of the internal link array. It is an implementation detail which applications do not need.
    /// </summary>
    public const int TrimThreshold = 32;

    /// <summary>
    /// The number of clean-ups between two removals of the links to garbage-collected receivers. It is an implementation detail which applications do not need.
    /// </summary>
    public const int WeakReferenceCheckThreshold = 32;

    /// <summary>
    /// Gets the maximum number of links (subscriptions) of the channel, as specified by <see cref="RadioServiceAttribute.MaxLinks"/>.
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
    /// Gets the broker of the channel. Cast it to the service interface, and call a method to send a message to every receiver.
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
/// Holds the receivers of a service interface and delivers messages to them.
/// </summary>
/// <typeparam name="TService">The service interface.</typeparam>
/// <remarks>
/// Applications normally use the channels of a radio through the <c>Open</c> and <c>Send</c> methods of <see cref="Radio"/> or <see cref="LocalRadio"/>.
/// Create an instance only for a standalone channel, which belongs to no radio.<br/>
/// All members are thread-safe.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// var channel = new Channel<IMessageService>();
/// using (var link = channel.Open(new MessageService())) // Subscribe.
/// {
///     channel.GetBroker().Message("Hello"); // Call every receiver of this channel.
/// } // Unsubscribe.
/// ]]></code>
/// </example>
public sealed class Channel<TService> : Channel, IChannel<TService>
    where TService : class, IRadioService
{
    private const int InitialCapacity = 1; // The capacity of the link array is always a power of two.
    private const int MinShrinkStart = 8;

    #region Link

    /// <summary>
    /// The subscription of one receiver, which the <c>Open</c> methods return. It is an <see cref="IDisposable"/>: dispose it to unsubscribe the receiver.
    /// </summary>
    /// <remarks>
    /// Keep the link as long as the receiver should get messages. If a link is lost without being disposed, the receiver stays subscribed and is kept alive
    /// (unless it was opened with a weak reference).<br/>
    /// The type of a field which holds a link is, for example, <c>Channel&lt;IMessageService&gt;.Link?</c>.
    /// </remarks>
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
        /// Gets a value indicating whether the receiver is subscribed. It is <see langword="false"/> after the link has been disposed.
        /// </summary>
        /// <remarks>
        /// If the receiver was opened with a weak reference and has been garbage collected, it stays <see langword="true"/> until the channel removes the link, for example during the next message.
        /// </remarks>
        public bool IsOpen => Volatile.Read(ref this.Index) != -1;

        /// <summary>
        /// Gets the receiver, unless it was opened with a weak reference and has been garbage collected.
        /// </summary>
        /// <param name="instance">When this method returns, contains the receiver, or <see langword="null"/> if it has been garbage collected.</param>
        /// <returns><see langword="true"/> if the receiver is alive, even if the link has been disposed; otherwise, <see langword="false"/>.</returns>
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
        /// Unsubscribes the receiver. It is the same as <see cref="Dispose"/>.
        /// </summary>
        /// <remarks>
        /// It can be called repeatedly, from any thread, and also from the receiver itself while it handles a message. It does not wait for a message which another thread is delivering.
        /// </remarks>
        public void Close()
            => this.channel.Remove(this);

        /// <summary>
        /// Unsubscribes the receiver. It is the same as <see cref="Close"/>.
        /// </summary>
        /// <remarks>
        /// It can be called repeatedly, from any thread, and also from the receiver itself while it handles a message. It does not wait for a message which another thread is delivering.
        /// </remarks>
        public void Dispose()
            => this.channel.Remove(this);
    }

    #endregion

    /// <summary>
    /// Gets the number of links (subscriptions) of the channel.
    /// </summary>
    /// <remarks>
    /// A link to a garbage-collected receiver is counted until the channel removes it.<br/>
    /// Each key of a radio has its own channel and its own count. To read it, get the channel with <see cref="LocalRadio.TryGetChannelWithKey{TService, TKey}(TKey, out Channel{TService})"/>.
    /// </remarks>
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
    /// Initializes a new instance of the <see cref="Channel{TService}"/> class, which belongs to no radio.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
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

    /// <summary>
    /// Subscribes a receiver. It gets every message which is sent through the broker of this channel, until the returned link is disposed.
    /// </summary>
    /// <param name="instance">The receiver.</param>
    /// <param name="useWeakReference">
    /// <see langword="false"/> (default): the channel keeps the receiver alive until the link is disposed.<br/>
    /// <see langword="true"/>: the channel does not keep the receiver alive. The caller must hold a reference to it. The subscription ends after the receiver is garbage collected,
    /// so the link does not have to be kept or disposed.
    /// </param>
    /// <returns>
    /// The link. Dispose it to unsubscribe the receiver.
    /// It is <see langword="null"/> only if the channel already has the maximum number of links (<see cref="RadioServiceAttribute.MaxLinks"/>, unlimited by default).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is null.</exception>
    public Link? Open(TService instance, bool useWeakReference = false)
    {
        ArgumentNullException.ThrowIfNull(instance);
        using (this.LockObject.EnterScope())
        {
            return this.OpenInternal(instance, useWeakReference);
        }
    }

    /// <summary>
    /// Gets the internal link array. Only the generated brokers should call it.
    /// </summary>
    /// <returns>The link array, which must not be modified, and an approximate number of links.</returns>
    /// <remarks>
    /// Other threads may change the array at any time. Read each entry with <c>Volatile.Read</c>, skip <see langword="null"/> entries, and check <see cref="Link.IsOpen"/>.
    /// CountHint is only meant for choosing the size of a buffer. It is not a limit for the iteration.
    /// </remarks>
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

    /// <summary>
    /// Gets the broker of the channel. Call a method of the broker to send a message to every receiver.
    /// </summary>
    /// <returns>The broker, which implements the service interface. It is always the same instance.</returns>
    /// <remarks>
    /// See <see cref="LocalRadio.Send{TService}"/> for the rules of the delivery (order, thread, and exceptions).
    /// </remarks>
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
