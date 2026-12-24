// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace CrossChannel;

/// <summary>
/// Marks an interface as a service interface. The source generator creates its broker and registers it, so no setup code is needed.
/// </summary>
/// <remarks>
/// The interface must also derive from <see cref="IRadioService"/> (error CCG002). The other rules are checked at compile time as well:
/// <list type="bullet">
/// <item><description>
/// Each method returns <see langword="void"/>, <see cref="Task"/>, <see cref="RadioResult{T}"/>, or <see cref="Task{TResult}"/> of <see cref="RadioResult{T}"/>.
/// Other types, such as <c>int</c>, <c>Task&lt;int&gt;</c>, and <c>ValueTask</c>, are not allowed (CCG003).
/// </description></item>
/// <item><description>
/// Messages are non-generic instance methods with by-value parameters. Properties, events, static abstract members, and
/// <see langword="ref"/>, <see langword="in"/>, or <see langword="out"/> parameters are not allowed (CCG004). Inherited members follow the same rules.
/// </description></item>
/// <item><description>
/// The interface is neither generic (CCG004) nor file-local (CCG005). If it is nested, the same applies to the containing types, and they must be <see langword="partial"/> (CCG001).
/// </description></item>
/// </list>
/// Each service interface has its own channel: a message sent through a base interface does not reach the receivers subscribed with a derived interface.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [RadioService(MaxLinks = 1)] // Only one receiver can subscribe at a time.
/// public interface IDialogService : IRadioService
/// {
///     Task<RadioResult<bool>> ConfirmAsync(string question);
/// }
/// ]]></code>
/// </example>
[AttributeUsage(AttributeTargets.Interface, AllowMultiple = false, Inherited = false)]
public sealed class RadioServiceAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RadioServiceAttribute"/> class.
    /// </summary>
    public RadioServiceAttribute()
    {
    }

    /// <summary>
    /// Gets or sets the maximum number of links (subscriptions) of one channel. The default is <see cref="int.MaxValue"/>.
    /// </summary>
    /// <remarks>
    /// When the channel is full, the <c>Open</c> methods return <see langword="null"/> instead of a link. Links to garbage-collected receivers are removed first, so they do not count.
    /// Each key has its own channel and its own limit. A value of 0 or less accepts no receivers.
    /// </remarks>
    public int MaxLinks { get; set; } = int.MaxValue;

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="CrossChannelServiceCollectionExtensions.AddCrossChannel"/> registers
    /// the service interface itself (as the broker) and <see cref="ISender{TService}"/>. The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="IChannel{TService}"/> is registered in either case.<br/>
    /// Set it to <see langword="false"/> if the service interface derives from <see cref="IDisposable"/>. Otherwise the container disposes the resolved broker,
    /// and this calls <see cref="IDisposable.Dispose"/> of every receiver.
    /// </remarks>
    public bool AutoRegisterServiceAndSender { get; set; } = true;
}
