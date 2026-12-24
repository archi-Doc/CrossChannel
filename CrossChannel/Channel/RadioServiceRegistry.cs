// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Threading;

namespace CrossChannel;

/// <summary>
/// Holds the registration of every service interface in the process. The generated code fills it, so applications normally do not need it.
/// </summary>
/// <remarks>
/// The service interfaces of an assembly are registered when code of that assembly is first used. Those of the application are registered before <c>Main</c> runs.
/// </remarks>
public static class RadioServiceRegistry
{
    // A hashtable with linear probing, which is lock-free for readers and locked for writers. Registrations are never removed.
    private static readonly Lock LockObject = new();
    private static RadioServiceRegistration?[] table = new RadioServiceRegistration?[16]; // The length is a power of two, and at most half of the entries are used.
    private static int count; // only use in writer lock

    private static class RegistrationCache<TService>
        where TService : class, IRadioService
    {
        private static RadioServiceRegistration? registration;
        private static Channel<TService>? emptyChannel;

        public static RadioServiceRegistration Registration
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Volatile.Read(ref registration) ?? InitializeRegistration();
        }

        public static Channel<TService> EmptyChannel
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Volatile.Read(ref emptyChannel) ?? InitializeEmptyChannel();
        }

        private static RadioServiceRegistration InitializeRegistration()
        {
            var value = GetRegistration(typeof(TService));
            Volatile.Write(ref registration, value);
            return value;
        }

        private static Channel<TService> InitializeEmptyChannel()
        {
            var value = (Channel<TService>)Registration.EmptyChannel;
            Volatile.Write(ref emptyChannel, value);
            return value;
        }
    }

    /// <summary>
    /// Gets all registrations at this moment, as a read-only copy.
    /// </summary>
    public static ICollection<RadioServiceRegistration> Registrations
        => Array.AsReadOnly(Volatile.Read(ref table).OfType<RadioServiceRegistration>().ToArray());

    /// <summary>
    /// Registers a service interface. The generated code calls it.
    /// </summary>
    /// <param name="registration">The registration.</param>
    /// <returns><see langword="true"/> if it was added; <see langword="false"/> if the service interface is already registered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="registration"/> is null.</exception>
    public static bool Register(RadioServiceRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        using (LockObject.EnterScope())
        {
            if (TryGetRegistration(registration.ServiceType) is not null)
            {
                return false;
            }

            var newTable = table;
            if (++count > newTable.Length / 2)
            {
                newTable = new RadioServiceRegistration?[newTable.Length * 2];
                foreach (var x in table)
                {
                    if (x is not null)
                    {
                        Add(newTable, x);
                    }
                }
            }

            Add(newTable, registration);
            Volatile.Write(ref table, newTable);
            return true;
        }

        static void Add(RadioServiceRegistration?[] table, RadioServiceRegistration registration)
        {
            var index = registration.ServiceType.GetHashCode() & (table.Length - 1);
            while (table[index] is not null)
            {
                index = (index + 1) & (table.Length - 1);
            }

            Volatile.Write(ref table[index], registration);
        }
    }

    /// <summary>
    /// Gets the registration of a service interface.
    /// </summary>
    /// <typeparam name="TService">The service interface.</typeparam>
    /// <returns>The registration.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RadioServiceRegistration GetRegistration<TService>()
        where TService : class, IRadioService
    {
        return RegistrationCache<TService>.Registration;
    }

    /// <summary>
    /// Gets the registration of a service interface which is known only at runtime.
    /// </summary>
    /// <param name="serviceType">The service interface.</param>
    /// <returns>The registration.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="serviceType"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
    public static RadioServiceRegistration GetRegistration(Type serviceType)
        => TryGetRegistration(serviceType) ?? throw new InvalidOperationException($"The radio service {serviceType.FullName} has not been registered. Make sure the interface has the RadioService attribute and derives from IRadioService.");

    /// <summary>
    /// Gets the shared channel which never has a receiver (<see cref="RadioServiceRegistration.EmptyChannel"/>), so sending through its broker does nothing.
    /// </summary>
    /// <typeparam name="TService">The service interface.</typeparam>
    /// <returns>The empty channel.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TService"/> is not a registered service interface: it is a class, or it has no <see cref="RadioServiceAttribute"/>.</exception>
    public static Channel<TService> GetEmptyChannel<TService>()
        where TService : class, IRadioService
        => RegistrationCache<TService>.EmptyChannel;

    /// <summary>
    /// Gets the registration of the specified service, or <see langword="null"/> if the service type is not registered.
    /// </summary>
    /// <param name="serviceType">The type of the service.</param>
    /// <returns>The registration, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is null.</exception>
    internal static RadioServiceRegistration? TryGetRegistration(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        var currentTable = Volatile.Read(ref table);
        for (var index = serviceType.GetHashCode(); ; index++)
        {
            var registration = Volatile.Read(in currentTable[index & (currentTable.Length - 1)]);
            if (registration is null || registration.ServiceType == serviceType)
            {
                return registration;
            }
        }
    }
}
