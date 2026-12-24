// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Threading;

namespace CrossChannel;

/// <summary>
/// Describes a service interface which is registered in <see cref="RadioServiceRegistry"/>. The generated code creates it, so applications normally do not need it.
/// </summary>
public class RadioServiceRegistration
{
    /// <summary>
    /// Gets the service interface.
    /// </summary>
    public Type ServiceType { get; }

    /// <summary>
    /// Gets the factory which creates the broker of a channel. The argument must be a <see cref="Channel{TService}"/> of <see cref="ServiceType"/>.
    /// </summary>
    public Func<Channel, object> BrokerFactory { get; }

    /// <summary>
    /// Gets the factory which creates a new <see cref="Channel{TService}"/> of <see cref="ServiceType"/>.
    /// </summary>
    public Func<Channel> ChannelFactory { get; }

    /// <summary>
    /// Gets the maximum number of links of a channel, as specified by <see cref="RadioServiceAttribute.MaxLinks"/>.
    /// </summary>
    public int MaxLinks { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="CrossChannelServiceCollectionExtensions.AddCrossChannel"/> registers the service interface itself and
    /// <see cref="ISender{TService}"/>, as specified by <see cref="RadioServiceAttribute.AutoRegisterServiceAndSender"/>.
    /// </summary>
    public bool AutoRegisterServiceAndSender { get; }

    /// <summary>
    /// Gets the shared channel which never has a receiver, so sending through its broker does nothing. It is used when no receiver is subscribed with a key.
    /// </summary>
    public Channel EmptyChannel
        => Volatile.Read(ref this.emptyChannel) ?? this.PrepareEmptyChannel();

    /// <summary>
    /// Gets the number of the service type (<see cref="Internal.TypeIndex"/>).<br/>
    /// It is taken from a channel, since <see cref="ServiceType"/> cannot be used as a type argument without reflection.
    /// </summary>
    internal int ServiceIndex
        => this.serviceIndex >= 0 ? this.serviceIndex : (this.serviceIndex = this.EmptyChannel.ServiceIndex);

    private Channel? emptyChannel;
    private int serviceIndex = -1;

    /// <summary>
    /// Initializes a new instance of the <see cref="RadioServiceRegistration"/> class. The generated code calls it.
    /// </summary>
    /// <param name="serviceType">The service interface.</param>
    /// <param name="brokerFactory">The factory which creates the broker of a channel.</param>
    /// <param name="channelFactory">The factory which creates a new channel.</param>
    /// <param name="maxLinks">The maximum number of links of a channel.</param>
    /// <param name="autoRegisterServiceAndSender">Whether to register the service interface itself and the sender in dependency injection.</param>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/>, <paramref name="brokerFactory"/>, or <paramref name="channelFactory"/> is null.</exception>
    public RadioServiceRegistration(Type serviceType, Func<Channel, object> brokerFactory, Func<Channel> channelFactory, int maxLinks, bool autoRegisterServiceAndSender)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        ArgumentNullException.ThrowIfNull(brokerFactory);
        ArgumentNullException.ThrowIfNull(channelFactory);
        this.ServiceType = serviceType;
        this.BrokerFactory = brokerFactory;
        this.ChannelFactory = channelFactory;
        this.MaxLinks = maxLinks;
        this.AutoRegisterServiceAndSender = autoRegisterServiceAndSender;
    }

    private Channel PrepareEmptyChannel()
    {
        var channel = this.ChannelFactory();
        channel.MaxLinks = 0; // Set before publishing the instance.
        return Interlocked.CompareExchange(ref this.emptyChannel, channel, null) ?? channel;
    }
}
