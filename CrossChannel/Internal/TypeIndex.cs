// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Threading;

namespace CrossChannel.Internal;

/// <summary>
/// Numbers the service types and the key types from zero, each in the order of their first use in the process.<br/>
/// <see cref="LocalRadio"/> uses the numbers as array indices. This is faster than looking the types up in a hashtable,
/// since the JIT compiles the number of an already initialized type as a constant.
/// </summary>
internal static class TypeIndex
{
    private static int serviceCount;
    private static int keyCount;

    /// <summary>
    /// Holds the number of a service type.
    /// </summary>
    /// <typeparam name="TService">The type of the service.</typeparam>
    internal static class Service<TService>
        where TService : class, IRadioService
    {
        public static readonly int Value = Interlocked.Increment(ref serviceCount) - 1;
    }

    /// <summary>
    /// Holds the number of a key type.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    internal static class Key<TKey>
        where TKey : notnull
    {
        public static readonly int Value = Interlocked.Increment(ref keyCount) - 1;
    }
}
