// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Threading;
using CrossChannel.Internal;

namespace CrossChannel;

/// <summary>
/// A radio with its own set of channels, so that several independent radios can coexist in one process.<br/>
/// Use the static <see cref="Radio"/> instead when a single, process-wide radio is enough (it is slightly faster).
/// </summary>
public class LocalRadio
{
    // The tables are indexed by the numbers of the types (TypeIndex). They are lock-free for readers and locked for writers:
    // an entry never changes once it is set, and a table which is too small is replaced by a larger copy.
    private readonly Lock lockObject = new();
    private Channel?[] channels = []; // [TService] -> Channel<TService>
    private KeyedChannelMap?[]?[] keyedMaps = []; // [TService][TKey] -> KeyedChannelMap<TKey>, whose channels are Channel<TService>

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalRadio"/> class.
    /// </summary>
    public LocalRadio()
    {
    }

    /// <summary>
    /// Gets the channel for the specified service type.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <returns>The channel for the specified service type.</returns>
    /// <exception cref="InvalidOperationException">The service type is not registered.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Channel<TService> GetChannel<TService>()
        where TService : class, IRadioService
        => Unsafe.As<Channel<TService>>(Find(Volatile.Read(ref this.channels), TypeIndex.Service<TService>.Value)) ?? this.AddChannel<TService>();

    /// <summary>
    /// Gets the channel for the specified service type.
    /// </summary>
    /// <param name="serviceType">The type of the service.</param>
    /// <returns>The channel for the specified service type.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The service type is not registered.</exception>
    public Channel GetChannel(Type serviceType)
    {
        var registration = RadioServiceRegistry.GetRegistration(serviceType);
        var serviceIndex = registration.ServiceIndex;
        return Find(Volatile.Read(ref this.channels), serviceIndex) ?? this.AddChannel(registration, serviceIndex);
    }

    /// <summary>
    /// Tries to get the keyed channel for the specified service type and key. No channel is created.<br/>
    /// A keyed channel is removed when its last link is closed, and a link opened on a removed channel is never reached by
    /// <see cref="SendWithKey{TService, TKey}(TKey)"/>; subscribe with <see cref="OpenWithKey{TService, TKey}(TService, TKey, bool)"/> instead.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="channel">When this method returns, contains the channel, if found; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the channel exists; otherwise, <see langword="false"/> (including when the service type is not registered).</returns>
    public bool TryGetChannelWithKey<TService, TKey>(TKey key, [MaybeNullWhen(false)] out Channel<TService> channel)
        where TService : class, IRadioService
        where TKey : notnull
        => RadioHelper.TryGetChannelWithKey(this.FindMap<TKey>(TypeIndex.Service<TService>.Value), key, out channel);

    /// <summary>
    /// Tries to get the keyed channel for the specified service type and key. No channel is created.<br/>
    /// A keyed channel is removed when its last link is closed, and a link opened on a removed channel is never reached by
    /// <see cref="SendWithKey{TService, TKey}(TKey)"/>; subscribe with <see cref="OpenWithKey{TService, TKey}(TService, TKey, bool)"/> instead.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="serviceType">The type of the service.</param>
    /// <param name="key">The key.</param>
    /// <param name="channel">When this method returns, contains the channel, if found; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the channel exists; otherwise, <see langword="false"/> (including when the service type is not registered).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    public bool TryGetChannelWithKey<TKey>(Type serviceType, TKey key, [MaybeNullWhen(false)] out Channel channel)
        where TKey : notnull
    {
        channel = RadioServiceRegistry.TryGetRegistration(serviceType) is { } registration ? this.FindMap<TKey>(registration.ServiceIndex)?.Find(key) : null;
        return channel is not null;
    }

    /// <summary>
    /// Subscribes the instance to the channel of the specified service type.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <param name="instance">The instance which receives the messages.</param>
    /// <param name="useWeakReference">
    /// <see langword="true"/> to hold the instance with a weak reference, so that the link is closed
    /// during sending or subscription cleanup after the instance is collected.
    /// </param>
    /// <returns>A link which unsubscribes the instance when disposed, or <see langword="null"/> if the channel is full (see <see cref="RadioServiceAttribute.MaxLinks"/>).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The service type is not registered.</exception>
    public Channel<TService>.Link? Open<TService>(TService instance, bool useWeakReference = false)
        where TService : class, IRadioService
    {
        var channel = this.GetChannel<TService>();
        return channel.Open(instance, useWeakReference);
    }

    /// <summary>
    /// Subscribes the instance to the keyed channel of the specified service type and key.<br/>
    /// The keyed channel is created on the first subscription and removed when its last link is closed.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="instance">The instance which receives the messages.</param>
    /// <param name="key">The key.</param>
    /// <param name="useWeakReference">
    /// <see langword="true"/> to hold the instance with a weak reference, so that the link is closed
    /// during sending or subscription cleanup after the instance is collected.
    /// </param>
    /// <returns>A link which unsubscribes the instance when disposed, or <see langword="null"/> if the channel is full (see <see cref="RadioServiceAttribute.MaxLinks"/>).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> or <paramref name="key"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The service type is not registered.</exception>
    public Channel<TService>.Link? OpenWithKey<TService, TKey>(TService instance, TKey key, bool useWeakReference = false)
        where TService : class, IRadioService
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(key);
        return RadioHelper.OpenWithKey(this.GetOrAddMap<TService, TKey>(), key, instance, useWeakReference);
    }

    /// <summary>
    /// Gets the broker of the channel of the specified service type.<br/>
    /// Calling a method of the broker invokes that method on every subscribed instance.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <returns>The broker.</returns>
    /// <exception cref="InvalidOperationException">The service type is not registered.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TService Send<TService>()
        where TService : class, IRadioService
    {
        return this.GetChannel<TService>().Broker;
    }

    /// <summary>
    /// Gets the broker of the keyed channel of the specified service type and key.<br/>
    /// Calling a method of the broker invokes that method on every instance subscribed with the key.
    /// The broker is bound to the channel found at call time; call this method again instead of caching the broker.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>The broker, or the broker of the shared empty channel (sending does nothing) if no channel exists for the key.</returns>
    /// <exception cref="InvalidOperationException">The service type is not registered.</exception>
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
