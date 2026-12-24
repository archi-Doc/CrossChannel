// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CrossChannel;

/// <summary>
/// Adds CrossChannel to dependency injection (<see cref="IServiceCollection"/>).
/// </summary>
public static class CrossChannelServiceCollectionExtensions
{
    /// <summary>
    /// Registers the types which receive and send messages, for every service interface.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="useLocalRadio">
    /// <see langword="true"/> (default): the messages go through a <see cref="LocalRadio"/> singleton, so each service provider has its own receivers.<br/>
    /// <see langword="false"/>: the messages go through the static <see cref="Radio"/>.
    /// </param>
    /// <returns>The service collection, so that calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    /// <remarks>
    /// The following singletons are registered:
    /// <list type="bullet">
    /// <item><description><see cref="IChannel{TService}"/>: subscribes receivers.</description></item>
    /// <item><description><see cref="ISender{TService}"/>: sends messages, with or without a key.</description></item>
    /// <item><description>The service interface itself: the broker, which sends messages without a key.</description></item>
    /// <item><description><see cref="LocalRadio"/>: the radio which the other types use, only if <paramref name="useLocalRadio"/> is <see langword="true"/>. Call it to subscribe with a key.</description></item>
    /// </list>
    /// If <see cref="RadioServiceAttribute.AutoRegisterServiceAndSender"/> of a service interface is <see langword="false"/>, only its <see cref="IChannel{TService}"/> is registered.<br/>
    /// Rules:
    /// <list type="bullet">
    /// <item><description>
    /// Receivers are not subscribed automatically. A receiver must be created, and it (or its owner) must call <see cref="IChannel{TService}.Open(TService, bool)"/>.
    /// </description></item>
    /// <item><description>
    /// Do not register a receiver as its service interface (<c>AddSingleton&lt;IMessageService, MessageService&gt;()</c>), because it replaces the broker.
    /// Register it as its own class (<c>AddSingleton&lt;MessageService&gt;()</c>).
    /// </description></item>
    /// <item><description>
    /// Existing registrations are kept, so a <see cref="LocalRadio"/> which was added before is used. Calling this method again adds only what is missing; use the same <paramref name="useLocalRadio"/>.
    /// </description></item>
    /// <item><description>
    /// Service interfaces of another assembly are found only if that assembly has already been used.
    /// If it may not have been, call <c>RuntimeHelpers.RunModuleConstructor(typeof(ILibraryService).Module.ModuleHandle)</c> first.
    /// </description></item>
    /// </list>
    /// </remarks>
    /// <example>
    /// <code><![CDATA[
    /// var services = new ServiceCollection();
    /// services.AddCrossChannel();
    /// services.AddSingleton<MessageLogger>(); // A receiver which subscribes itself in its constructor (see IChannel<TService>).
    /// var provider = services.BuildServiceProvider();
    ///
    /// provider.GetRequiredService<MessageLogger>(); // Create the receiver.
    /// provider.GetRequiredService<ISender<IMessageService>>().Send().Message("Hello");
    /// provider.GetRequiredService<IMessageService>().Message("Hello"); // The same.
    /// ]]></code>
    /// </example>
    public static IServiceCollection AddCrossChannel(this IServiceCollection services, bool useLocalRadio = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (useLocalRadio)
        {// Use a LocalRadio instance.
            services.TryAddSingleton<LocalRadio>();
            foreach (var x in RadioServiceRegistry.Registrations)
            {
                var serviceType = x.ServiceType;
                services.TryAdd(new ServiceDescriptor(typeof(IChannel<>).MakeGenericType(serviceType), sp => sp.GetRequiredService<LocalRadio>().GetChannel(serviceType), ServiceLifetime.Singleton)); // IChannel<ISomeService> -> Channel
                if (x.AutoRegisterServiceAndSender)
                {
                    services.TryAdd(new ServiceDescriptor(serviceType, sp => sp.GetRequiredService<LocalRadio>().GetChannel(serviceType).GetBroker(), ServiceLifetime.Singleton)); // ISomeService -> Broker
                    services.TryAdd(new ServiceDescriptor(typeof(ISender<>).MakeGenericType(serviceType), typeof(LocalRadioSender<>).MakeGenericType(serviceType), ServiceLifetime.Singleton)); // ISender<ISomeService> -> LocalRadioSender<ISomeService>
                }
            }
        }
        else
        {// Use the static Radio.
            foreach (var x in RadioServiceRegistry.Registrations)
            {
                var serviceType = x.ServiceType;
                services.TryAdd(new ServiceDescriptor(typeof(IChannel<>).MakeGenericType(serviceType), sp => Radio.GetChannel(serviceType), ServiceLifetime.Singleton)); // IChannel<ISomeService> -> Channel
                if (x.AutoRegisterServiceAndSender)
                {
                    services.TryAdd(new ServiceDescriptor(serviceType, sp => Radio.GetChannel(serviceType).GetBroker(), ServiceLifetime.Singleton)); // ISomeService -> Broker
                    services.TryAdd(new ServiceDescriptor(typeof(ISender<>).MakeGenericType(serviceType), typeof(StaticRadioSender<>).MakeGenericType(serviceType), ServiceLifetime.Singleton)); // ISender<ISomeService> -> StaticRadioSender<ISomeService>
                }
            }
        }

        return services;
    }
}
