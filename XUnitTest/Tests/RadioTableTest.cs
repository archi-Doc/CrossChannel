// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossChannel;
using Xunit;

namespace XUnitTest;

/// <summary>
/// The registry holds the services in a hashtable, and a radio holds its channels and keyed maps in arrays.<br/>
/// These tests use hundreds of service types and key types, so that the tables grow several times while other threads use them.
/// </summary>
public class RadioTableTest
{
    private const int Threads = 4;
    private const int Size = 16;

    /// <summary>
    /// The generator does not support generic services, so these services are registered by the test.
    /// </summary>
    /// <typeparam name="T">The type which distinguishes the services.</typeparam>
    public interface INumberedService<T> : IRadioService
    {
    }

    public interface ILateService : IRadioService
    {
        void Run();
    }

    public interface IWrongFactoryService : IRadioService
    {
    }

    private interface IVisitor
    {
        void Visit<T>()
            where T : class, new();
    }

    [Fact]
    public async Task HundredsOfServices()
    {
        // Every thread registers the same services, and only one of the threads succeeds for each service.
        var registrar = new Registrar();
        await VisitOnEveryThread(registrar);
        registrar.Added.Count.Is(Size * Size);
        var registrations = RadioServiceRegistry.Registrations;
        foreach (var x in registrar.Added)
        {
            ReferenceEquals(RadioServiceRegistry.GetRegistration(x.ServiceType), x).IsTrue();
            registrations.Count(y => y.ServiceType == x.ServiceType).Is(1);
            RadioServiceRegistry.Register(new(x.ServiceType, x.BrokerFactory, x.ChannelFactory, 1, true)).IsFalse(); // Not replaced.
        }

        // Every thread gets the same channel, whether it uses the type argument or the type object.
        var radio = new LocalRadio();
        var collector = new ChannelCollector(radio);
        await VisitOnEveryThread(collector);
        collector.Channels.Count.Is(Size * Size);
        collector.Channels.Values.Distinct().Count().Is(Size * Size);
        foreach (var (type, channel) in collector.Channels)
        {
            ReferenceEquals(radio.GetChannel(type), channel).IsTrue();
            ReferenceEquals(new LocalRadio().GetChannel(type), channel).IsFalse();
        }
    }

    [Fact]
    public async Task HundredsOfKeyTypes()
    {
        var radio = new LocalRadio();
        using var link = radio.OpenWithKey<ICounterService, int>(new CounterService(), 1);

        // The links opened by the threads must meet in a single channel for each key type.
        await VisitOnEveryThread(new KeyOpener(radio));
        VisitAll(new KeyVerifier(radio));
        radio.SendWithKey<ICounterService, int>(1).One().Count.Is(1);
    }

    [Fact]
    public void ServiceRegisteredLaterIsFoundByTheSameRadio()
    {
        var radio = new LocalRadio();
        var service = new LateService();
        for (var i = 0; i < 2; i++)
        {// A failed lookup must not affect the following ones.
            Assert.Throws<InvalidOperationException>(() => radio.GetChannel<ILateService>());
            Assert.Throws<InvalidOperationException>(() => radio.GetChannel(typeof(ILateService)));
            Assert.Throws<InvalidOperationException>(() => radio.Send<ILateService>());
            Assert.Throws<InvalidOperationException>(() => radio.SendWithKey<ILateService, int>(1));
            Assert.Throws<InvalidOperationException>(() => radio.OpenWithKey<ILateService, int>(service, 1));
            Assert.Throws<InvalidOperationException>(() => RadioServiceRegistry.GetEmptyChannel<ILateService>());
            radio.TryGetChannelWithKey<ILateService, int>(1, out _).IsFalse();
            radio.TryGetChannelWithKey(typeof(ILateService), 1, out _).IsFalse();
        }

        RadioServiceRegistry.Register(new(typeof(ILateService), static x => new LateBroker((Channel<ILateService>)x), static () => new Channel<ILateService>(), int.MaxValue, false)).IsTrue();

        radio.TryGetChannelWithKey(typeof(ILateService), 1, out _).IsFalse(); // Registered, but not opened yet.
        using (radio.Open<ILateService>(service))
        using (radio.OpenWithKey<ILateService, int>(service, 1))
        {
            radio.Send<ILateService>().Run();
            radio.SendWithKey<ILateService, int>(1).Run();
            radio.SendWithKey<ILateService, int>(2).Run();
            service.Count.Is(2);

            ReferenceEquals(radio.GetChannel(typeof(ILateService)), radio.GetChannel<ILateService>()).IsTrue();
            radio.TryGetChannelWithKey<ILateService, int>(1, out var channel).IsTrue();
            radio.TryGetChannelWithKey(typeof(ILateService), 1, out var untyped).IsTrue();
            ReferenceEquals(channel, untyped).IsTrue();
        }
    }

    [Fact]
    public void ChannelFactoryOfAnotherServiceIsRejected()
    {// A radio does not check the type of a channel when it reads its tables, so a wrong channel must never be stored.
        RadioServiceRegistry.Register(new(typeof(IWrongFactoryService), static _ => new object(), static () => new Channel<ITestService>(), 1, false)).IsTrue();

        var radio = new LocalRadio();
        using var link = radio.Open<ITestService>(new TestService());
        for (var i = 0; i < 2; i++)
        {
            Assert.Throws<InvalidOperationException>(() => radio.GetChannel<IWrongFactoryService>());
            Assert.Throws<InvalidOperationException>(() => radio.Send<IWrongFactoryService>());
            Assert.Throws<InvalidOperationException>(() => Radio.GetChannel<IWrongFactoryService>());
            Assert.Throws<InvalidCastException>(() => RadioServiceRegistry.GetEmptyChannel<IWrongFactoryService>());
        }

        // The channel of the other service is not affected.
        radio.Send<ITestService>().Double(1).SequenceEqual([2,]).IsTrue();
    }

    private static async Task VisitOnEveryThread(IVisitor visitor)
    {
        using var barrier = new Barrier(Threads);
        await Task.WhenAll(Enumerable.Range(0, Threads).Select(_ => Task.Factory.StartNew(
            () =>
            {
                barrier.SignalAndWait(TestContext.Current.CancellationToken);
                VisitAll(visitor);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));
    }

    /// <summary>
    /// Visits (<see cref="Size"/> * <see cref="Size"/>) distinct types.
    /// </summary>
    private static void VisitAll(IVisitor visitor)
    {
        VisitRows<object>(visitor, Size);

        static void VisitRows<T>(IVisitor visitor, int remaining)
        {
            if (remaining > 0)
            {
                VisitColumns<T, object>(visitor, Size);
                VisitRows<Nested<T>>(visitor, remaining - 1);
            }
        }

        static void VisitColumns<T1, T2>(IVisitor visitor, int remaining)
        {
            if (remaining > 0)
            {
                visitor.Visit<Pair<T1, T2>>();
                VisitColumns<T1, Nested<T2>>(visitor, remaining - 1);
            }
        }
    }

    private static class Key<T>
        where T : class, new()
    {
        public static readonly T Value = new();
    }

    private sealed class Nested<T>;

    private sealed class Pair<T1, T2>;

    private sealed class NumberedBroker<T> : INumberedService<T>;

    private sealed class LateService : ILateService
    {
        public int Count { get; private set; }

        public void Run() => this.Count++;
    }

    private sealed class LateBroker(Channel<ILateService> channel) : ILateService
    {
        public void Run()
        {
            foreach (var x in channel.DangerousGetLinks().Links)
            {
                if (x is not null && x.TryGetInstance(out var instance))
                {
                    instance.Run();
                }
            }
        }
    }

    private sealed class Registrar : IVisitor
    {
        public ConcurrentQueue<RadioServiceRegistration> Added { get; } = new();

        public void Visit<T>()
            where T : class, new()
        {
            var registration = new RadioServiceRegistration(typeof(INumberedService<T>), static _ => new NumberedBroker<T>(), static () => new Channel<INumberedService<T>>(), int.MaxValue, false);
            if (RadioServiceRegistry.Register(registration))
            {
                this.Added.Enqueue(registration);
            }

            // Whichever thread has added it, it must be found from now on, and so must the others while the hashtable grows.
            RadioServiceRegistry.GetRegistration(typeof(INumberedService<T>)).ServiceType.Is(typeof(INumberedService<T>));
            RadioServiceRegistry.GetRegistration(typeof(ITestService)).ServiceType.Is(typeof(ITestService));
        }
    }

    private sealed class ChannelCollector(LocalRadio radio) : IVisitor
    {
        public ConcurrentDictionary<Type, Channel> Channels { get; } = new();

        public void Visit<T>()
            where T : class, new()
        {
            var type = typeof(INumberedService<T>);
            var channel = Environment.CurrentManagedThreadId % 2 == 0 ? radio.GetChannel<INumberedService<T>>() : radio.GetChannel(type);
            channel.IsInstanceOf<Channel<INumberedService<T>>>();
            ReferenceEquals(this.Channels.GetOrAdd(type, channel), channel).IsTrue();
            ReferenceEquals(radio.GetChannel<INumberedService<T>>(), channel).IsTrue();
        }
    }

    private sealed class KeyOpener(LocalRadio radio) : IVisitor
    {
        public void Visit<T>()
            where T : class, new()
        {
            radio.OpenWithKey<ICounterService, T>(new CounterService(), Key<T>.Value).IsNotNull();
            radio.TryGetChannelWithKey<ICounterService, T>(Key<T>.Value, out _).IsTrue();
        }
    }

    private sealed class KeyVerifier(LocalRadio radio) : IVisitor
    {
        public void Visit<T>()
            where T : class, new()
        {
            radio.TryGetChannelWithKey<ICounterService, T>(Key<T>.Value, out var channel).IsTrue();
            channel!.Count.Is(Threads);
            radio.TryGetChannelWithKey(typeof(ICounterService), Key<T>.Value, out var untyped).IsTrue();
            ReferenceEquals(channel, untyped).IsTrue();
            radio.SendWithKey<ICounterService, T>(Key<T>.Value).One().Count.Is(Threads);

            // Another service and another radio have their own maps.
            radio.TryGetChannelWithKey<ITestService, T>(Key<T>.Value, out _).IsFalse();
            new LocalRadio().TryGetChannelWithKey<ICounterService, T>(Key<T>.Value, out _).IsFalse();
        }
    }
}
