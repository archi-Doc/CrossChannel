// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

#pragma warning disable SA1210 // Using directives should be ordered alphabetically by namespace

global using System;
global using System.Collections;
global using System.Collections.Generic;
global using System.Diagnostics.CodeAnalysis;
global using System.Linq;
global using System.Runtime.CompilerServices;
global using System.Threading.Tasks;
using System.Threading;
using CrossChannel.Internal;

namespace CrossChannel;

/// <summary>
/// The process-wide radio. Subscribe receivers with <see cref="Open{TService}(TService, bool)"/>, and send messages to them with <see cref="Send{TService}"/>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>The type argument <c>TService</c> is always the service interface (see <see cref="RadioServiceAttribute"/>), never the class of the receiver.</description></item>
/// <item><description>A message is delivered directly, on the thread of the sender, to the receivers which are subscribed at that moment. Nothing is queued or stored for later receivers.</description></item>
/// <item><description>The radio keeps a receiver alive until its link is disposed. Dispose every link which is no longer needed.</description></item>
/// <item><description>All members are thread-safe.</description></item>
/// </list>
/// Use <see cref="LocalRadio"/>, which has the same methods, if independent sets of receivers are needed (for example, for each window or each unit test).
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [RadioService]
/// public interface IMessageService : IRadioService
/// {
///     void Message(string text);
/// }
///
/// public class MessageService : IMessageService
/// {
///     public void Message(string text)
///         => Console.WriteLine(text);
/// }
///
/// using (var link = Radio.Open<IMessageService>(new MessageService())) // Subscribe.
/// {
///     Radio.Send<IMessageService>().Message("Hello"); // Call every receiver.
/// } // Unsubscribe.
/// ]]></code>
/// </example>
public static class Radio
{// CrossChannel by Romeo
    #region Cache

    internal static class ChannelCache<TService>
        where TService : class, IRadioService
    {
        private static Channel<TService>? channel;

        public static Channel<TService> Channel
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Volatile.Read(ref channel) ?? Initialize();
        }

        private static Channel<TService> Initialize()
        {
            var value = SharedRadio.GetChannel<TService>();
            Volatile.Write(ref channel, value);
            return value;
        }
    }

    /// <summary>
    /// Caches the keyed map of <typeparamref name="TService"/> and <typeparamref name="TKey"/>, so that keyed operations skip the lookup in <see cref="SharedRadio"/>.<br/>
    /// Maps are never removed from the radio, so the cached map never goes stale. The map is added only by
    /// <see cref="GetOrAddMap"/>, which caches it before any channel is added to it, so a missing cache means that no channel exists.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    private static class KeyedMapCache<TService, TKey>
        where TService : class, IRadioService
        where TKey : notnull
    {
        private static KeyedChannelMap<TKey>? map;

        /// <summary>
        /// Gets the keyed map, or <see langword="null"/> if no channel has been opened with the service type and the key type.
        /// </summary>
        /// <returns>The map, or <see langword="null"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyedChannelMap<TKey>? TryGetMap()
            => Volatile.Read(ref map);

        /// <summary>
        /// Gets the keyed map, adding it if it does not exist.
        /// </summary>
        /// <returns>The map.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyedChannelMap<TKey> GetOrAddMap()
            => Volatile.Read(ref map) ?? Initialize();

        private static KeyedChannelMap<TKey> Initialize()
        {
            var value = SharedRadio.GetOrAddMap<TService, TKey>();
            Volatile.Write(ref map, value);
            return value;
        }
    }

    private static readonly LocalRadio SharedRadio = new(); // Holds the channels. The classes above only cache them.

    #endregion

    /// <summary>
    /// Gets the channel of a service interface, for example to read the number of subscriptions (<see cref="Channel{TService}.Count"/>). It is created on first use.
    /// </summary>
    /// <typeparam name="TService">The service interface.</typeparam>
    /// <returns>The channel of the receivers which are subscribed without a key. It is always the same instance.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Channel<TService> GetChannel<TService>()
        where TService : class, IRadioService
        => ChannelCache<TService>.Channel;

    /// <summary>
    /// Gets the channel of a service interface which is known only at runtime.
    /// </summary>
    /// <param name="serviceType">The service interface.</param>
    /// <returns>The same instance as <see cref="GetChannel{TService}"/> returns.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="serviceType"/> is not a registered service interface.</exception>
    public static Channel GetChannel(Type serviceType)
        => SharedRadio.GetChannel(serviceType);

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
    public static bool TryGetChannelWithKey<TService, TKey>(TKey key, [MaybeNullWhen(false)] out Channel<TService> channel)
        where TService : class, IRadioService
        where TKey : notnull
        => RadioHelper.TryGetChannelWithKey(KeyedMapCache<TService, TKey>.TryGetMap(), key, out channel);

    /// <summary>
    /// Gets the channel of a key if it exists, for a service interface which is known only at runtime. It does not create a channel.
    /// </summary>
    /// <typeparam name="TKey">The type of the key. It must be the type which was used to subscribe.</typeparam>
    /// <param name="serviceType">The service interface.</param>
    /// <param name="key">The key.</param>
    /// <param name="channel">When this method returns, contains the channel, or <see langword="null"/> if it does not exist.</param>
    /// <returns><see langword="true"/> if the channel exists; otherwise, <see langword="false"/> (also if <paramref name="serviceType"/> is not a registered service interface).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    public static bool TryGetChannelWithKey<TKey>(Type serviceType, TKey key, [MaybeNullWhen(false)] out Channel channel)
        where TKey : notnull
        => SharedRadio.TryGetChannelWithKey(serviceType, key, out channel);

    /// <summary>
    /// Subscribes a receiver to the messages of a service interface. It gets every message sent with <see cref="Send{TService}"/>, until the returned link is disposed.
    /// </summary>
    /// <typeparam name="TService">
    /// The service interface. Always write it, as in <c>Radio.Open&lt;IMessageService&gt;(new MessageService())</c>.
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
    public static Channel<TService>.Link? Open<TService>(TService instance, bool useWeakReference = false)
        where TService : class, IRadioService
    {
        var channel = ChannelCache<TService>.Channel;
        return channel.Open(instance, useWeakReference);
    }

    /// <summary>
    /// Subscribes a receiver to the messages of a key. It gets every message sent with <see cref="SendWithKey{TService, TKey}(TKey)"/> and the same key, until the returned link is disposed.
    /// </summary>
    /// <typeparam name="TService">
    /// The service interface. Always write both type arguments, as in <c>Radio.OpenWithKey&lt;IMessageService, int&gt;(new MessageService(), 1)</c>.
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
    /// using (var link = Radio.OpenWithKey<IMessageService, int>(new MessageService(), 1))
    /// {
    ///     Radio.SendWithKey<IMessageService, int>(1).Message("Hello"); // Received.
    ///     Radio.SendWithKey<IMessageService, int>(2).Message("Hello"); // Not received: another key.
    ///     Radio.Send<IMessageService>().Message("Hello"); // Not received: no key.
    /// }
    /// ]]></code>
    /// </example>
    public static Channel<TService>.Link? OpenWithKey<TService, TKey>(TService instance, TKey key, bool useWeakReference = false)
        where TService : class, IRadioService
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(key);
        return RadioHelper.OpenWithKey(KeyedMapCache<TService, TKey>.GetOrAddMap(), key, instance, useWeakReference);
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
    public static TService Send<TService>()
        where TService : class, IRadioService
    {
        return ChannelCache<TService>.Channel.Broker;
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
    public static TService SendWithKey<TService, TKey>(TKey key)
        where TService : class, IRadioService
        where TKey : notnull
        => RadioHelper.SendWithKey<TService, TKey>(KeyedMapCache<TService, TKey>.TryGetMap(), key);
}
