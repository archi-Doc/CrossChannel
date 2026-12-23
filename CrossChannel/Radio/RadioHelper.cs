// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using CrossChannel.Internal;

namespace CrossChannel;

/// <summary>
/// The keyed channel operations shared by <see cref="Radio"/> and <see cref="LocalRadio"/>.<br/>
/// The keyed channels of a service type and a key type are held by a <see cref="KeyedChannelMap{TKey}"/>
/// (key -> <see cref="Channel{TService}"/>), which belongs to a <see cref="LocalRadio"/> and is never removed.<br/>
/// The two types determine the types of the map and of its channels, so they are cast without a check.
/// </summary>
internal static class RadioHelper
{
    /// <summary>
    /// Tries to get the channel associated with the key from the keyed map of <typeparamref name="TService"/> and <typeparamref name="TKey"/>.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="map">The keyed map, or <see langword="null"/> if it does not exist.</param>
    /// <param name="key">The key.</param>
    /// <param name="channel">When this method returns, contains the channel, if it is found.</param>
    /// <returns><see langword="true"/> if the channel is found; otherwise, <see langword="false"/>.</returns>
    public static bool TryGetChannelWithKey<TService, TKey>(KeyedChannelMap<TKey>? map, TKey key, [MaybeNullWhen(false)] out Channel<TService> channel)
        where TService : class, IRadioService
        where TKey : notnull
    {
        channel = Unsafe.As<Channel<TService>>(map?.Find(key));
        return channel is not null;
    }

    /// <summary>
    /// Gets the broker of the channel associated with the key, or the broker of the empty channel if it is not found.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="map">The keyed map of <typeparamref name="TService"/> and <typeparamref name="TKey"/>, or <see langword="null"/> if it does not exist.</param>
    /// <param name="key">The key.</param>
    /// <returns>The broker.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TService SendWithKey<TService, TKey>(KeyedChannelMap<TKey>? map, TKey key)
        where TService : class, IRadioService
        where TKey : notnull
        => (Unsafe.As<Channel<TService>>(map?.Find(key)) ?? RadioServiceRegistry.GetEmptyChannel<TService>()).Broker;

    /// <summary>
    /// Registers the instance in the channel associated with the key, creating the channel if it does not exist.<br/>
    /// The caller validates <paramref name="instance"/> and <paramref name="key"/> before getting or adding <paramref name="map"/>.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="map">The keyed map of <typeparamref name="TService"/> and <typeparamref name="TKey"/>.</param>
    /// <param name="key">The key.</param>
    /// <param name="instance">The instance to register.</param>
    /// <param name="useWeakReference">Indicates whether to use a weak reference for the instance.</param>
    /// <returns>A link, or <see langword="null"/> if the channel is full.</returns>
    public static Channel<TService>.Link? OpenWithKey<TService, TKey>(KeyedChannelMap<TKey> map, TKey key, TService instance, bool useWeakReference)
        where TService : class, IRadioService
        where TKey : notnull
    {
        var hash = key.GetHashCode();
        using (map.LockObject.EnterScope())
        {// A keyed channel shares this lock with the map, so the node and the link must be added in a single scope.
         // Otherwise another thread could detach the channel (by closing its last link) before the link is added.
            if (map.Find(key, hash) is { } existing)
            {
                return Unsafe.As<Channel<TService>>(existing).OpenInternal(instance, useWeakReference);
            }

            var channel = new Channel<TService>(map);
            var link = channel.OpenInternal(instance, useWeakReference);
            if (link is not null)
            {// Do not leave an empty channel in the map.
                map.Add(key, hash, channel);
            }

            return link;
        }
    }
}
