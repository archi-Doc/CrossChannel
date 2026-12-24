// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace CrossChannel;

/// <summary>
/// Subscribes receivers to the messages of a service interface. Inject it into classes which receive messages.
/// </summary>
/// <typeparam name="TService">The service interface.</typeparam>
/// <remarks>
/// <see cref="CrossChannelServiceCollectionExtensions.AddCrossChannel"/> registers it for every service interface, and <see cref="Channel{TService}"/> implements it.<br/>
/// It has no method to subscribe with a key. For that, inject <see cref="LocalRadio"/> and call <see cref="LocalRadio.OpenWithKey{TService, TKey}(TService, TKey, bool)"/>.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// public sealed class MessageLogger : IMessageService, IDisposable
/// {
///     private readonly Channel<IMessageService>.Link? link;
///
///     public MessageLogger(IChannel<IMessageService> channel)
///         => this.link = channel.Open(this); // Subscribe.
///
///     public void Message(string text)
///         => Console.WriteLine(text);
///
///     public void Dispose()
///         => this.link?.Dispose(); // Unsubscribe.
/// }
/// ]]></code>
/// </example>
public interface IChannel<TService>
    where TService : class, IRadioService
{
    /// <summary>
    /// Subscribes a receiver. It gets every message which is sent without a key, until the returned link is disposed.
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
    Channel<TService>.Link? Open(TService instance, bool useWeakReference = false);
}
