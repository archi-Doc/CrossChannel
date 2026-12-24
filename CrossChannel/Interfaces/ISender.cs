// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace CrossChannel;

/// <summary>
/// Sends messages to the receivers of a service interface. Inject it into classes which send messages.
/// </summary>
/// <typeparam name="TService">The service interface.</typeparam>
/// <remarks>
/// <see cref="CrossChannelServiceCollectionExtensions.AddCrossChannel"/> registers it for every service interface,
/// unless <see cref="RadioServiceAttribute.AutoRegisterServiceAndSender"/> is <see langword="false"/>.<br/>
/// A class which sends only without a key can also inject the service interface itself, which is resolved to the same broker as <see cref="Send"/>.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// public class Greeter
/// {
///     private readonly ISender<IMessageService> sender;
///
///     public Greeter(ISender<IMessageService> sender)
///         => this.sender = sender;
///
///     public void GreetAll()
///         => this.sender.Send().Message("Hello"); // The receivers subscribed without a key.
///
///     public void Greet(int userId)
///         => this.sender.SendWithKey(userId).Message("Hello"); // The receivers subscribed with the key.
/// }
/// ]]></code>
/// </example>
public interface ISender<TService>
    where TService : class, IRadioService
{
    /// <summary>
    /// Gets the broker of the service interface. Call a method of the broker to send a message to every receiver which is subscribed without a key.
    /// </summary>
    /// <returns>The broker, which implements the service interface.</returns>
    /// <remarks>
    /// See <see cref="LocalRadio.Send{TService}"/> for the rules of the delivery (order, thread, and exceptions).
    /// </remarks>
    TService Send();

    /// <summary>
    /// Gets the broker of a key. Call a method of the broker to send a message to every receiver which is subscribed with the same key.
    /// </summary>
    /// <typeparam name="TKey">The type of the key. It must be the type which was used to subscribe: the <see cref="int"/> key 1 and the <see cref="long"/> key 1 are different.</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>The broker, which implements the service interface. If no receiver is subscribed with the key, sending does nothing.</returns>
    /// <remarks>
    /// Do not keep the broker. Call this method for each message, because the channel of a key is removed when its last link is closed.
    /// </remarks>
    TService SendWithKey<TKey>(TKey key)
        where TKey : notnull;
}

/// <summary>
/// An <see cref="ISender{TService}"/> which sends through the static <see cref="Radio"/>.
/// </summary>
/// <typeparam name="TService">The type of the service.</typeparam>
internal sealed class StaticRadioSender<TService> : ISender<TService>
    where TService : class, IRadioService
{
    public StaticRadioSender()
    {
    }

    /// <inheritdoc/>
    public TService Send()
        => Radio.Send<TService>();

    /// <inheritdoc/>
    public TService SendWithKey<TKey>(TKey key)
        where TKey : notnull
        => Radio.SendWithKey<TService, TKey>(key);
}

/// <summary>
/// An <see cref="ISender{TService}"/> which sends through a <see cref="LocalRadio"/> instance.
/// </summary>
/// <typeparam name="TService">The type of the service.</typeparam>
internal sealed class LocalRadioSender<TService> : ISender<TService>
    where TService : class, IRadioService
{
    private readonly LocalRadio radio;
    private readonly TService broker; // The channel of a LocalRadio is never replaced, so its broker is constant.

    public LocalRadioSender(LocalRadio radio)
    {
        this.radio = radio;
        this.broker = radio.Send<TService>();
    }

    /// <inheritdoc/>
    public TService Send()
        => this.broker;

    /// <inheritdoc/>
    public TService SendWithKey<TKey>(TKey key)
        where TKey : notnull
        => this.radio.SendWithKey<TService, TKey>(key);
}
