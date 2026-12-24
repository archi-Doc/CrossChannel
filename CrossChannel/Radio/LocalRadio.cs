// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Threading;
using CrossChannel.Internal;

namespace CrossChannel;

/// <summary>
/// A radio with its own receivers. It has the same methods as the process-wide <see cref="Radio"/>, but it is independent of it and of the other instances.
/// </summary>
/// <remarks>
/// Create one for each scope which should not share messages, for example a window, a tenant, or a unit test. Receivers get only the messages which are sent through the same instance.<br/>
/// Read the remarks of <see cref="Radio"/> as well. All members are thread-safe. An instance does not have to be disposed.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// var radio = new LocalRadio();
/// using (var link = radio.Open<IMessageService>(new MessageService())) // Subscribe.
/// {
///     radio.Send<IMessageService>().Message("Hello"); // Call every receiver of this radio.
///     Radio.Send<IMessageService>().Message("Hello"); // Not received: another radio.
/// } // Unsubscribe.
/// ]]></code>
/// </example>
public class LocalRadio
{
    // The tables are indexed by the numbers of the types (TypeIndex). They are lock-free for readers and locked for writers:
    // an entry never changes once it is set, and a table which is too small is replaced by a larger copy.
    private readonly Lock lockObject = new();
    private Channel?[] channels = []; // [TService] -> Channel<TService>
    private KeyedChannelMap?[]?[] keyedMaps = []; // [TService][TKey] -> KeyedChannelMap<TKey>, whose channels are Channel<TService>

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalRadio"/> class, which has no receivers.
    /// </summary>
    public LocalRadio()
    {
    }

    /// <summary>
    /// Gets the channel of a service interface, for example to read the number of subscriptions (<see cref="Channel{TService}.Count"/>). It is created on first use.
    /// </summary>
    /// <typeparam name="TService">The service interface.</typeparam>
    /// <returns>The channel of the receivers which are subscribed without a key. It is always the same instance.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Channel<TService> GetChannel<TService>()
        where TService : class, IRadioService
        => Unsafe.As<Channel<TService>>(Find(Volatile.Read(ref this.channels), TypeIndex.Service<TService>.Value)) ?? this.AddChannel<TService>();

    /// <summary>
    /// Gets the channel of a service interface which is known only at runtime.
    /// </summary>
    /// <param name="serviceType">The service interface.</param>
    /// <returns>The same instance as <see cref="GetChannel{TService}"/> returns.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="serviceType"/> is not a registered service interface.</exception>
    public Channel GetChannel(Type serviceType)
    {
        var registration = RadioServiceRegistry.GetRegistration(serviceType);
        var serviceIndex = registration.ServiceIndex;
        return Find(Volatile.Read(ref this.channels), serviceIndex) ?? this.AddChannel(registration, serviceIndex);
    }

    /// <summary>
    /// Gets the channel of a key if it exists, for example to read the number of subscriptions. It does not create a channel.
    /// </summary>
    /// <typeparam name="TService">The service interface.</typeparam>
    /// <typeparam name="TKey">The type of the key. It must be the type which was used to subscribe.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="channel">When this method returns, contains the channel, or <see langword="null"/> if it does not exist.</param>
    /// <returns><see langword="true"/> if the channel exists; otherwise, <see langword="false"/> (also if <typeparamref name="TService"/> is not a registered service interface).</returns>
    /// <remarks>
    /// The channel of a key exists only while it has a link. Do not subscribe with the <c>Open</c> method of the returned channel: if the channel has been removed in the meantime,
    /// <see cref="SendWithKey{TService, TKey}(TKey)"/> does not reach it. Use <see cref="OpenWithKey{TService, TKey}(TService, TKey, bool)"/> instead.
    /// </remarks>
    public bool TryGetChannelWithKey<TService, TKey>(TKey key, [MaybeNullWhen(false)] out Channel<TService> channel)
        where TService : class, IRadioService
        where TKey : notnull
        => RadioHelper.TryGetChannelWithKey(this.FindMap<TKey>(TypeIndex.Service<TService>.Value), key, out channel);

    /// <summary>
    /// Gets the channel of a key if it exists, for a service interface which is known only at runtime. It does not create a channel.
    /// </summary>
    /// <typeparam name="TKey">The type of the key. It must be the type which was used to subscribe.</typeparam>
    /// <param name="serviceType">The service interface.</param>
    /// <param name="key">The key.</param>
    /// <param name="channel">When this method returns, contains the channel, or <see langword="null"/> if it does not exist.</param>
    /// <returns><see langword="true"/> if the channel exists; otherwise, <see langword="false"/> (also if <paramref name="serviceType"/> is not a registered service interface).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    public bool TryGetChannelWithKey<TKey>(Type serviceType, TKey key, [MaybeNullWhen(false)] out Channel channel)
        where TKey : notnull
    {
        channel = RadioServiceRegistry.TryGetRegistration(serviceType) is { } registration ? this.FindMap<TKey>(registration.ServiceIndex)?.Find(key) : null;
        return channel is not null;
    }

    /// <summary>
    /// Subscribes a receiver to the messages of a service interface. It gets every message sent with <see cref="Send{TService}"/>, until the returned link is disposed.
    /// </summary>
    /// <typeparam name="TService">
    /// The service interface. Always write it, as in <c>radio.Open&lt;IMessageService&gt;(new MessageService())</c>.
    /// Without it, the compiler infers the class <c>MessageService</c>, and this method throws <see cref="InvalidOperationException"/>.
    /// </typeparam>
    /// <param name="instance">The receiver.</param>
    /// <param name="useWeakReference">
    /// <see langword="false"/> (default): the radio keeps the receiver alive until the link is disposed.<br/>
    /// <see langword="true"/>: the radio does not keep the receiver alive. The caller must hold a reference to it. The subscription ends after the receiver is garbage collected,
    /// so the link does not have to be kept or disposed.
    /// </param>
    /// <returns>
    /// The link. Dispose it to unsubscribe the receiver.
    /// It is <see langword="null"/> only if the channel already has the maximum number of links (<see cref="RadioServiceAttribute.MaxLinks"/>, unlimited by default).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is null.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
    /// <remarks>
    /// Each call creates a new link, so a receiver which is opened twice gets each message twice.
    /// </remarks>
    public Channel<TService>.Link? Open<TService>(TService instance, bool useWeakReference = false)
        where TService : class, IRadioService
    {
        var channel = this.GetChannel<TService>();
        return channel.Open(instance, useWeakReference);
    }

    /// <summary>
    /// Subscribes a receiver to the messages of a key. It gets every message sent with <see cref="SendWithKey{TService, TKey}(TKey)"/> and the same key, until the returned link is disposed.
    /// </summary>
    /// <typeparam name="TService">
    /// The service interface. Always write both type arguments, as in <c>radio.OpenWithKey&lt;IMessageService, int&gt;(new MessageService(), 1)</c>.
    /// Without them, the compiler infers the class <c>MessageService</c>, and this method throws <see cref="InvalidOperationException"/>.
    /// </typeparam>
    /// <typeparam name="TKey">The type of the key. It is a part of the key: the <see cref="int"/> key 1 and the <see cref="long"/> key 1 are different.</typeparam>
    /// <param name="instance">The receiver.</param>
    /// <param name="key">The key. Its <see cref="object.Equals(object?)"/> and <see cref="object.GetHashCode"/> must not change while the receiver is subscribed.</param>
    /// <param name="useWeakReference">
    /// <see langword="false"/> (default): the radio keeps the receiver alive until the link is disposed.<br/>
    /// <see langword="true"/>: the radio does not keep the receiver alive. The caller must hold a reference to it. The subscription ends after the receiver is garbage collected,
    /// so the link does not have to be kept or disposed.
    /// </param>
    /// <returns>
    /// The link. Dispose it to unsubscribe the receiver.
    /// It is <see langword="null"/> only if the channel of the key already has the maximum number of links (<see cref="RadioServiceAttribute.MaxLinks"/>, unlimited by default).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> or <paramref name="key"/> is null.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
    /// <remarks>
    /// The receiver does not get the messages sent with <see cref="Send{TService}"/>. The channel of a key is created with its first link and removed with its last link.
    /// </remarks>
    /// <example>
    /// <code><![CDATA[
    /// var radio = new LocalRadio();
    /// using (var link = radio.OpenWithKey<IMessageService, int>(new MessageService(), 1))
    /// {
    ///     radio.SendWithKey<IMessageService, int>(1).Message("Hello"); // Received.
    ///     radio.SendWithKey<IMessageService, int>(2).Message("Hello"); // Not received: another key.
    ///     radio.Send<IMessageService>().Message("Hello"); // Not received: no key.
    /// }
    /// ]]></code>
    /// </example>
    public Channel<TService>.Link? OpenWithKey<TService, TKey>(TService instance, TKey key, bool useWeakReference = false)
        where TService : class, IRadioService
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(key);
        return RadioHelper.OpenWithKey(this.GetOrAddMap<TService, TKey>(), key, instance, useWeakReference);
    }

    /// <summary>
    /// Gets the broker of a service interface. Call a method of the broker to send a message to every receiver which is subscribed without a key.
    /// </summary>
    /// <typeparam name="TService">The service interface.</typeparam>
    /// <returns>The broker, which implements the service interface. It is always the same instance, so it can be kept.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
    /// <remarks>
    /// <list type="bullet">
    /// <item><description>
    /// The receivers are called one after another on the current thread, before the method of the broker returns. Their order is not guaranteed.
    /// An <see langword="async"/> receiver runs on this thread until its first incomplete <see langword="await"/>, and then continues like any other <see langword="async"/> method.
    /// </description></item>
    /// <item><description>
    /// The task of an asynchronous method completes when the tasks of all receivers have completed.
    /// If receivers fail, <see langword="await"/> throws the first exception, and <see cref="Task.Exception"/> has the exceptions of all receivers.
    /// </description></item>
    /// <item><description>Without a receiver, nothing happens: a <see cref="RadioResult{T}"/> is empty, and a task is already completed.</description></item>
    /// <item><description>
    /// If a receiver throws an exception, the sender gets it, and the remaining receivers are not called.
    /// If the method returns a task, the exception is in this task, which fails at once without waiting for the receivers which have already started.
    /// </description></item>
    /// <item><description>
    /// An <see langword="async"/> receiver does not throw but returns a failed task, so all receivers are called.
    /// Do not implement a <see langword="void"/> method as <c>async void</c>, because the sender cannot get its exceptions.
    /// </description></item>
    /// </list>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TService Send<TService>()
        where TService : class, IRadioService
    {
        return this.GetChannel<TService>().Broker;
    }

    /// <summary>
    /// Gets the broker of a key. Call a method of the broker to send a message to every receiver which is subscribed with the same key (<see cref="OpenWithKey{TService, TKey}(TService, TKey, bool)"/>).
    /// </summary>
    /// <typeparam name="TService">The service interface.</typeparam>
    /// <typeparam name="TKey">The type of the key. It must be the type which was used to subscribe: the <see cref="int"/> key 1 and the <see cref="long"/> key 1 are different.</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>The broker, which implements the service interface. If no receiver is subscribed with the key, sending does nothing.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
    /// <remarks>
    /// Do not keep the broker. Call this method for each message, because the channel of a key is removed when its last link is closed.<br/>
    /// The rules of the delivery (order, thread, and exceptions) are the same as for <see cref="Send{TService}"/>.
    /// </remarks>
    public TService SendWithKey<TService, TKey>(TKey key)
        where TService : class, IRadioService
        where TKey : notnull
        => RadioHelper.SendWithKey<TService, TKey>(this.FindMap<TKey>(TypeIndex.Service<TService>.Value), key);

    /// <summary>
    /// Gets the keyed map of <typeparamref name="TService"/> and <typeparamref name="TKey"/>, adding it if it does not exist. Maps are never removed.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <returns>The map.</returns>
    internal KeyedChannelMap<TKey> GetOrAddMap<TService, TKey>()
        where TService : class, IRadioService
        where TKey : notnull
    {
        var serviceIndex = TypeIndex.Service<TService>.Value;
        return this.FindMap<TKey>(serviceIndex) ?? this.AddMap<TKey>(serviceIndex);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T? Find<T>(T?[] table, int index)
        where T : class
        => (uint)index < (uint)table.Length ? Volatile.Read(in table[index]) : null;

    /// <summary>
    /// Gets the reference to an entry, so that it can be set. The lock must be held.
    /// </summary>
    /// <typeparam name="T">The type of the entries.</typeparam>
    /// <param name="table">The table, which is replaced if it is too small.</param>
    /// <param name="index">The index of the entry.</param>
    /// <returns>The reference to the entry.</returns>
    private static ref T? GetEntry<T>(ref T?[] table, int index)
        where T : class
    {
        if (index >= table.Length)
        {
            var newTable = new T?[Math.Max(index + 1, table.Length * 2)];
            Array.Copy(table, newTable, table.Length);
            Volatile.Write(ref table, newTable);
        }

        return ref table[index];
    }

    /// <summary>
    /// Gets the keyed map of the service type and <typeparamref name="TKey"/>.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="serviceIndex">The number of the service type.</param>
    /// <returns>The map, or <see langword="null"/> if no channel has been opened with the service type and the key type.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private KeyedChannelMap<TKey>? FindMap<TKey>(int serviceIndex)
        where TKey : notnull
        => Find(Volatile.Read(ref this.keyedMaps), serviceIndex) is { } maps ? Unsafe.As<KeyedChannelMap<TKey>>(Find(maps, TypeIndex.Key<TKey>.Value)) : null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Channel<TService> AddChannel<TService>()
        where TService : class, IRadioService
        => Unsafe.As<Channel<TService>>(this.AddChannel(RadioServiceRegistry.GetRegistration<TService>(), TypeIndex.Service<TService>.Value));

    private Channel AddChannel(RadioServiceRegistration registration, int serviceIndex)
    {
        using (this.lockObject.EnterScope())
        {
            if (Find(this.channels, serviceIndex) is { } existing)
            {// Another thread has added it.
                return existing;
            }

            var channel = registration.ChannelFactory();
            if (channel.ServiceIndex != serviceIndex)
            {// The factory is supplied from outside, and the entry is cast without a check when it is read.
                throw new InvalidOperationException($"The channel factory of the radio service {registration.ServiceType.FullName} has created a channel of another service.");
            }

            Volatile.Write(ref GetEntry(ref this.channels, serviceIndex), channel);
            return channel;
        }
    }

    private KeyedChannelMap<TKey> AddMap<TKey>(int serviceIndex)
        where TKey : notnull
    {
        using (this.lockObject.EnterScope())
        {
            if (this.FindMap<TKey>(serviceIndex) is { } existing)
            {// Another thread has added it.
                return existing;
            }

            var map = new KeyedChannelMap<TKey>();
            ref var maps = ref GetEntry(ref this.keyedMaps, serviceIndex);
            maps ??= [];
            Volatile.Write(ref GetEntry(ref maps, TypeIndex.Key<TKey>.Value), map);
            return map;
        }
    }
}
