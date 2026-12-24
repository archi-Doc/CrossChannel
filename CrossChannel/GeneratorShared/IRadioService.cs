// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace CrossChannel;

/// <summary>
/// The base of every service interface. A service interface defines messages as methods: receivers implement it, and senders call it.
/// </summary>
/// <remarks>
/// To define a service interface, derive it from <see cref="IRadioService"/> and add <see cref="RadioServiceAttribute"/>. Both are required.<br/>
/// Each method must return <see langword="void"/>, <see cref="Task"/>, <see cref="RadioResult{T}"/>, or <see cref="Task{TResult}"/> of <see cref="RadioResult{T}"/>.
/// See <see cref="RadioServiceAttribute"/> for all the rules.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [RadioService]
/// public interface ICalcService : IRadioService
/// {
///     void Reset(); // No return value.
///
///     RadioResult<int> Double(int x); // One value per receiver.
///
///     Task SaveAsync(CancellationToken cancellationToken); // Completes when every receiver has completed.
///
///     Task<RadioResult<int>> LoadAsync(); // One value per receiver, when every receiver has completed.
/// }
///
/// public class CalcService : ICalcService
/// {
///     public void Reset()
///     {
///     }
///
///     public RadioResult<int> Double(int x)
///         => new(x * 2);
///
///     public Task SaveAsync(CancellationToken cancellationToken)
///         => Task.Delay(10, cancellationToken);
///
///     public async Task<RadioResult<int>> LoadAsync()
///     {
///         await Task.Delay(10);
///         return new(1);
///     }
/// }
/// ]]></code>
/// </example>
public interface IRadioService
{
}
