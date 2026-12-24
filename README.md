# CrossChannel

[![Nuget](https://img.shields.io/nuget/v/Arc.CrossChannel)](https://www.nuget.org/packages/Arc.CrossChannel) [![Build and Test](https://github.com/archi-Doc/CrossChannel/actions/workflows/test.yml/badge.svg)](https://github.com/archi-Doc/CrossChannel/actions/workflows/test.yml)

CrossChannel is a fast, type-safe publish/subscribe (Pub/Sub) library for .NET 11.

A message is a method of a C# interface. Receivers implement the interface, and senders call it. A source generator creates the code which passes each call to all receivers.

- [Overview](#overview)
- [Quick Start](#quick-start)
- [Features](#features): [Service interfaces](#service-interfaces) · [Links](#links) · [Return values](#return-values) · [Asynchronous methods](#asynchronous-methods) · [Keyed channels](#keyed-channels) · [Weak references](#weak-references) · [Maximum number of links](#maximum-number-of-links) · [LocalRadio](#localradio) · [Dependency injection](#dependency-injection) · [Standalone channels](#standalone-channels) · [FieldCopier](#fieldcopier) · [Native AOT](#native-aot)
- [Notes](#notes): [Rules to follow](#rules-to-follow) · [Delivery](#delivery) · [Thread safety](#thread-safety) · [Troubleshooting](#troubleshooting)
- [Other Information](#other-information): [API summary](#api-summary) · [Compile errors](#compile-errors) · [Generator options](#generator-options) · [Performance](#performance) · [Upgrading](#upgrading) · [Development](#development) · [License](#license)



## Overview

- **Type-safe**: messages are interface methods, so the compiler checks every call.
- **Fast**: the delivery code is generated at compile time. Sending uses no reflection, and in most cases it allocates nothing.
- **Return values and async**: a sender can get a value from each receiver, and wait until all receivers have completed.
- **Keys**: a message can be sent only to the receivers of a key, such as a user ID.
- **Weak references**: a receiver can be garbage collected without unsubscribing.
- **Scopes**: use the process-wide `Radio`, independent `LocalRadio` instances, or dependency injection.
- **Native AOT** and trimming are supported.

CrossChannel works inside one process. It calls the receivers directly, on the thread of the sender. It has no message queue, does not keep messages for later receivers, and does not switch threads.

| Term | Meaning |
| --- | --- |
| **Service interface** | An interface which defines messages as methods. It has the `[RadioService]` attribute and derives from `IRadioService`. |
| **Receiver** | An object which implements the service interface and gets the messages (a subscriber). |
| **Link** | The subscription of one receiver (`Channel<TService>.Link`). `Open` returns it, and disposing it unsubscribes the receiver. |
| **Broker** | A generated object which implements the service interface. `Send` returns it, and it passes each call to all receivers. |
| **Channel** | The receivers of one service interface, or of one key (`Channel<TService>`). |
| **Radio** | A set of channels: the static `Radio`, or an instance of `LocalRadio`. |

### Requirements

- .NET 11 or later
- .NET 11 SDK (11.0.100 or later) or Visual Studio 2026 (18.12 or later)

### Installation

```sh
dotnet add package Arc.CrossChannel
```

The package contains the library and its source generator. The namespace is `CrossChannel`. No setup code is needed.



## Quick Start

First, define a service interface and a receiver.

```csharp
using CrossChannel;

[RadioService] // Required.
public interface IMessageService : IRadioService // Required.
{
    void Message(string text);
}

public class MessageService : IMessageService
{
    private readonly string name;

    public MessageService(string name)
        => this.name = name;

    public void Message(string text)
        => Console.WriteLine($"{this.name}: {text}");
}
```

Then subscribe the receiver and send messages.

```csharp
using CrossChannel;

using (var link = Radio.Open<IMessageService>(new MessageService("A"))) // Subscribe.
{
    Radio.Send<IMessageService>().Message("Hello"); // A: Hello
} // Unsubscribe.

Radio.Send<IMessageService>().Message("Hello"); // Nothing happens, since there is no receiver.
```

If the receiver lives longer, keep the link in a field and dispose it at the end.

```csharp
public sealed class MessageWindow : IMessageService, IDisposable
{
    private readonly Channel<IMessageService>.Link? link;

    public MessageWindow()
        => this.link = Radio.Open<IMessageService>(this); // Subscribe.

    public void Message(string text)
        => Console.WriteLine($"Window: {text}");

    public void Dispose()
        => this.link?.Dispose(); // Unsubscribe.
}
```

To try it, run the [QuickStart](https://github.com/archi-Doc/CrossChannel/tree/main/QuickStart) project.



## Features

### Service interfaces

The return type of a method decides what the sender gets.

| Return type | Receiver returns | Sender gets |
| --- | --- | --- |
| `void` | - | - |
| `RadioResult<T>` | `new(value)`, or `default` for no value | One value per receiver |
| `Task` | A task | A task which completes when all receivers have completed |
| `Task<RadioResult<T>>` | A task with `new(value)` or `default` | A task with one value per receiver |

- Other return types, such as `int`, `Task<int>`, and `ValueTask`, are compile errors.
- Parameters can have any type, and are passed by value (not `ref`, `in`, or `out`).
- Only methods are allowed: no properties, events, or generic methods. The interface itself cannot be generic.
- The interface can be in a shared project which both the senders and the receivers reference. If it is nested in another type, the containing types must be `partial`.
- Inherited methods and methods with a default implementation are messages too.
- A class can implement several service interfaces. Open it once for each of them.

### Links

`Open` subscribes a receiver and returns a link.

```csharp
var link = Radio.Open<IMessageService>(new MessageService("A"));
Radio.Send<IMessageService>().Message("Hello"); // A: Hello
link?.Dispose(); // Unsubscribe. Close() is the same, and both can be called repeatedly.
```

- The radio keeps the receiver alive until the link is disposed. If you lose the link, the receiver stays in memory and keeps getting messages.
- `Open` returns `null` only if the channel is full. By default, there is [no limit](#maximum-number-of-links).
- If you open the same receiver twice, there are two links, and it gets each message twice.
- `link.IsOpen` tells whether the receiver is subscribed, and `Radio.GetChannel<IMessageService>().Count` is the number of links.

### Return values

A receiver returns zero or one value, and the sender gets the values of all receivers as a `RadioResult<T>`.

```csharp
[RadioService]
public interface ICalcService : IRadioService
{
    RadioResult<int> Double(int x);
}

public class CalcService : ICalcService
{
    public RadioResult<int> Double(int x)
        => new(x * 2); // Return default if there is no value.
}
```

```csharp
using var link1 = Radio.Open<ICalcService>(new CalcService());
using var link2 = Radio.Open<ICalcService>(new CalcService());

RadioResult<int> results = Radio.Send<ICalcService>().Double(2); // [4, 4]

if (results.TryGetFirst(out var value)) { } // One value: 4
foreach (var x in results) { } // All values: 4, 4
var sum = results.Sum(); // LINQ: 8
var count = results.Count; // 2
var isEmpty = results.IsEmpty; // false. It is true if no receiver has returned a value.
```

- `null` is a value too, and is different from no value (`default`). Write `RadioResult<T>.FromValue(null)`, not `new(null)`, which does not compile or throws an exception. Do the same for an empty collection expression (`[]`).
- To return several values from one receiver, use a collection as `T`, for example `RadioResult<int[]>`.
- If `T` is a type such as `object`, return an array with `RadioResult<T>.FromValue(array)`. With `new(array)`, the sender may get only the first element.

### Asynchronous methods

```csharp
[RadioService]
public interface IFileService : IRadioService
{
    Task SaveAsync(CancellationToken cancellationToken);

    Task<RadioResult<int>> CountAsync();
}

public class FileService : IFileService
{
    public async Task SaveAsync(CancellationToken cancellationToken)
        => await Task.Delay(10, cancellationToken);

    public async Task<RadioResult<int>> CountAsync()
    {
        await Task.Delay(10);
        return new(1);
    }
}
```

```csharp
using var link1 = Radio.Open<IFileService>(new FileService());
using var link2 = Radio.Open<IFileService>(new FileService());

await Radio.Send<IFileService>().SaveAsync(CancellationToken.None); // Wait for all receivers.
RadioResult<int> results = await Radio.Send<IFileService>().CountAsync(); // [1, 1]
```

- The receivers are started one after another, and then run at the same time. Each one runs on the thread of the sender until its first incomplete `await`, and then continues like any other `async` method.
- `await` throws the first exception. To get the exceptions of all receivers, keep the task and read `task.Exception.InnerExceptions`.
- If no receiver has failed but one was canceled, the task is canceled.

### Keyed channels

`OpenWithKey` and `SendWithKey` deliver messages only between the same keys.

```csharp
using (Radio.OpenWithKey<IMessageService, int>(new MessageService("User 1"), 1)) // Subscribe with the key 1.
{
    Radio.SendWithKey<IMessageService, int>(1).Message("Hello"); // User 1: Hello
    Radio.SendWithKey<IMessageService, int>(2).Message("Hello"); // Not received: another key.
    Radio.SendWithKey<IMessageService, long>(1).Message("Hello"); // Not received: another key type.
    Radio.Send<IMessageService>().Message("Hello"); // Not received: no key.
}
```

- A key can be of any type with stable `Equals` and `GetHashCode`, for example `int`, `string`, `Guid`, or a record. It must not be `null`.
- Messages with and without a key are separate. To get both, open the receiver twice: once with `Open` and once with `OpenWithKey`.
- Call `SendWithKey` for each message, and do not keep the broker. The channel of a key is removed when its last link is closed, so unused keys take no memory.
- To get the number of links of a key, write `Radio.TryGetChannelWithKey<IMessageService, int>(1, out var channel) ? channel.Count : 0`.

### Weak references

With `useWeakReference: true`, the radio does not keep the receiver alive.

```csharp
public class MessageView : IMessageService
{
    public MessageView()
        => Radio.Open<IMessageService>(this, useWeakReference: true); // The link does not have to be disposed.

    public void Message(string text)
        => Console.WriteLine($"View: {text}");
}
```

- Something else must hold a reference to the receiver, for example the window which shows the view. Otherwise the receiver can disappear at any time.
- The receiver gets messages until it is actually garbage collected. To stop it earlier, dispose the link.

### Maximum number of links

`MaxLinks` limits the number of links of a channel. When the channel is full, `Open` returns `null`. Each key has its own limit.

```csharp
[RadioService(MaxLinks = 1)] // Only one receiver at a time.
public interface IDialogService : IRadioService
{
    Task<RadioResult<bool>> ConfirmAsync(string question);
}
```

### LocalRadio

`Radio` is shared by the whole process. `LocalRadio` has the same methods, but each instance has its own receivers. Use it, for example, for each window or each unit test.

```csharp
var radio = new LocalRadio();
using (radio.Open<IMessageService>(new MessageService("Local")))
{
    radio.Send<IMessageService>().Message("Hello"); // Local: Hello
    Radio.Send<IMessageService>().Message("Hello"); // Not received: another radio.
}
```

### Dependency injection

`AddCrossChannel` adds the following singletons to an `IServiceCollection`, for every service interface.

| Type | Purpose |
| --- | --- |
| `IChannel<TService>` | Subscribe receivers with `Open`. |
| `ISender<TService>` | Send messages with `Send` and `SendWithKey`. |
| `TService` (the service interface) | The broker. Call it to send messages without a key. |
| `LocalRadio` | The radio which the other types use. Call it for everything else, such as `OpenWithKey`. |

A complete example (a console app also needs the package `Microsoft.Extensions.DependencyInjection`):

```csharp
using CrossChannel;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddCrossChannel();
services.AddSingleton<MessageLogger>();
services.AddSingleton<Greeter>();
using var provider = services.BuildServiceProvider();

provider.GetRequiredService<MessageLogger>(); // Create the receiver, which subscribes itself.
provider.GetRequiredService<Greeter>().Greet(); // Logger: Hello

public sealed class MessageLogger : IMessageService, IDisposable
{
    private readonly Channel<IMessageService>.Link? link;

    public MessageLogger(IChannel<IMessageService> channel)
        => this.link = channel.Open(this);

    public void Message(string text)
        => Console.WriteLine($"Logger: {text}");

    public void Dispose()
        => this.link?.Dispose();
}

public class Greeter
{
    private readonly ISender<IMessageService> sender;

    public Greeter(ISender<IMessageService> sender)
        => this.sender = sender;

    public void Greet()
        => this.sender.Send().Message("Hello");
}
```

- Receivers are not subscribed automatically. Something must create the receiver, and `Open` must be called.
- Do not register a receiver as its service interface (`AddSingleton<IMessageService, MessageService>()`), because it replaces the broker. Register it as its own class.
- `AddCrossChannel(false)` uses the static `Radio` instead of a `LocalRadio` singleton.
- `AddCrossChannel` keeps existing registrations, for example a `LocalRadio` which you have added before.
- `[RadioService(AutoRegisterServiceAndSender = false)]` registers only `IChannel<TService>`. Use it if the service interface derives from `IDisposable`. Otherwise the container disposes the broker, and the broker calls `Dispose` of every receiver.
- Service interfaces of another assembly are added only if that assembly has already been used. If one is missing, call `RuntimeHelpers.RunModuleConstructor(typeof(ILibraryService).Module.ModuleHandle)` before `AddCrossChannel`.

### Standalone channels

A `Channel<TService>` can be used without a radio.

```csharp
var channel = new Channel<IMessageService>();
using var link = channel.Open(new MessageService("Direct"));
channel.GetBroker().Message("Hello"); // Direct: Hello
```

### FieldCopier

`FieldCopier` is a separate utility. It copies all instance fields from one object to another object of the same class, including private, readonly, and inherited fields.

```csharp
public class Settings
{
    public int Level { get; init; }
}
```

```csharp
var source = new Settings { Level = 1 };
var destination = new Settings();
FieldCopier.Copy(ref source, ref destination); // destination.Level is 1.
```

- It is a shallow copy: both objects share the objects which the fields refer to. The elements of arrays are not copied.
- It copies the fields of the type argument and its base classes. If the variables have the type of a base class, the fields of the derived class are not copied.
- Both objects must exist. `string` is not supported.
- Under Native AOT it uses reflection, which is slower. A generic method which calls it must have `[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.AllFields)]` on its type parameter, or the trimmer reports a warning.

### Native AOT

All features work with Native AOT and trimming, without any setting other than `<PublishAot>true</PublishAot>` in your project.



## Notes

### Rules to follow

1. Always write the service interface as the type argument: `Radio.Open<IMessageService>(receiver)`. `Radio.Open(new MessageService("A"))` compiles, but it throws `InvalidOperationException`, because the compiler infers the class `MessageService`.
2. Dispose every link, or use a weak reference.
3. Subscribe and send with the same radio, the same service interface, and the same key type. A message sent through a base interface does not reach the receivers of a derived interface.
4. Do not keep the broker of `SendWithKey`. The broker of `Send` can be kept.
5. Do not rely on the order of the receivers.
6. Make the receivers thread-safe if messages are sent from several threads.
7. Switch to the UI thread in the receiver if it updates the UI and messages are sent from another thread.
8. Do not implement a `void` method as `async void`: the sender cannot wait for it, and its exception can end the process. Let the method of the service interface return `Task`.

### Delivery

- **Timing**: `void` and `RadioResult<T>` methods return after all receivers have been called. A message reaches only the receivers which are subscribed at that moment.
- **No receiver**: nothing happens. A `RadioResult<T>` is empty, and a task is already completed.
- **Exceptions**: if a receiver throws an exception, the sender gets it, and the remaining receivers are not called. If the method returns a task, the exception is in this task, which fails at once without waiting for the receivers which have already started.
- **Exceptions of `async` receivers**: an `async` method does not throw but returns a failed task. So all receivers are called, and the task of the sender fails when all of them have completed.
- **Changes during a delivery**: a receiver can subscribe, unsubscribe, and send messages while it handles a message. A receiver which unsubscribes before its turn is not called. A receiver which subscribes may or may not get the current message.

### Thread safety

- Radios, channels, and links can be used from any thread.
- Sending does not take a lock, so several threads can call the same receiver at the same time.
- Disposing a link does not wait for a message which another thread is delivering. The receiver may still be called for a short time.

### Troubleshooting

**`InvalidOperationException`: "The radio service ... has not been registered"**

- The type in the message is a class: write the service interface as the type argument.
- The interface has no `[RadioService]`. The compiler does not report this.
- The build shows the warning CS9057: the compiler is too old for the source generator. Update the SDK or Visual Studio.

**A receiver gets no messages**

- The sender uses a different radio, service interface, key, or type of the key.
- The link has been disposed, or the receiver was opened with a weak reference and has been garbage collected.
- `Open` returned `null` because of `MaxLinks`.
- With dependency injection, the receiver has not been created.

**With dependency injection, a message reaches only one receiver**

- A receiver is registered as its service interface, and replaces the broker.



## Other Information

### API summary

```csharp
// The static class Radio and the class LocalRadio have the same methods.
Channel<TService>.Link? Open<TService>(TService instance, bool useWeakReference = false);
Channel<TService>.Link? OpenWithKey<TService, TKey>(TService instance, TKey key, bool useWeakReference = false);
TService Send<TService>();
TService SendWithKey<TService, TKey>(TKey key); // If no receiver has the key, sending does nothing.
Channel<TService> GetChannel<TService>();
Channel GetChannel(Type serviceType);
bool TryGetChannelWithKey<TService, TKey>(TKey key, out Channel<TService> channel);
bool TryGetChannelWithKey<TKey>(Type serviceType, TKey key, out Channel channel);

public sealed class Channel<TService> : Channel, IChannel<TService>
{
    public Channel(); // A standalone channel.
    public int Count { get; } // The number of links.
    public int MaxLinks { get; }
    public Link? Open(TService instance, bool useWeakReference = false);
    public TService GetBroker();

    public sealed class Link : IDisposable
    {
        public bool IsOpen { get; }
        public bool TryGetInstance(out TService instance); // false if the receiver has been garbage collected.
        public void Close(); // The same as Dispose().
        public void Dispose();
    }
}

public readonly struct RadioResult<T> : IEnumerable<T>, IEquatable<RadioResult<T>>
{
    public RadioResult(T result);
    public RadioResult(T[] results);
    public static RadioResult<T> Empty { get; } // The same as default.
    public static RadioResult<T> FromValue(T value);
    public static RadioResult<T> FromArray(T[] results);
    public bool IsEmpty { get; }
    public int Count { get; }
    public bool TryGetFirst(out T result);
}

public interface IChannel<TService>
{
    Channel<TService>.Link? Open(TService instance, bool useWeakReference = false);
}

public interface ISender<TService>
{
    TService Send();
    TService SendWithKey<TKey>(TKey key);
}

// Extension method of IServiceCollection
IServiceCollection AddCrossChannel(bool useLocalRadio = true);

// Attribute of a service interface (default values)
[RadioService(MaxLinks = int.MaxValue, AutoRegisterServiceAndSender = true)]

public static class FieldCopier
{
    public static void Copy<T>(ref T source, ref T destination) where T : class;
    public static CopyDelegate<T> GetDelegate<T>() where T : class;
}
```

`TService` is always a service interface, and `TKey` can be any type. `Open` and `OpenWithKey` throw `ArgumentNullException` for a null argument. The methods of a radio throw `InvalidOperationException` if `TService` is not a registered service interface, except `TryGetChannelWithKey`, which returns `false`.

`RadioServiceRegistry`, `RadioServiceRegistration`, `RadioTask`, and `Channel<TService>.DangerousGetLinks` are public only for the generated code.

### Compile errors

| ID | Cause |
| --- | --- |
| CCG001 | A type which contains a service interface is not `partial`. |
| CCG002 | An interface with `[RadioService]` does not derive from `IRadioService`. |
| CCG003 | The return type of a method is not `void`, `Task`, `RadioResult<T>`, or `Task<RadioResult<T>>` (the tasks can be nullable), or `T` is `dynamic`. |
| CCG004 | An unsupported declaration: a generic interface or containing type, a property, an event, a generic method, a static abstract member, a protected abstract method, a `ref` return, or a `ref`, `in`, `out`, or `ref readonly` parameter. |
| CCG005 | A service interface, or a type which contains it, is file-local (`file`). |

### Generator options

To look at the generated code, run `dotnet build --no-incremental -p:EmitCompilerGeneratedFiles=true` and see the folder `obj/<configuration>/net11.0/generated`.

`[CrossChannelGeneratorOptions(GenerateToFile = true)]` on any interface writes the generated code to the folder `Generated` beside its source file, if that folder exists. Then the files must be compiled as a part of the project, and they are up to date only from the next build. Most projects do not need this option.

### Performance

Time and allocated memory to subscribe, send the messages, and unsubscribe:

| Library | 1 receiver, 1 message | 1 receiver, 8 messages | 8 receivers, 8 messages |
| --- | --- | --- | --- |
| CrossChannel `Radio` | 29 ns, 48 B | 31 ns, 48 B | 276 ns, 384 B |
| CrossChannel `LocalRadio` | 29 ns, 48 B | 31 ns, 48 B | 271 ns, 384 B |
| [MessagePipe](https://github.com/Cysharp/MessagePipe) 2.0.0 | 60 ns, 56 B | 72 ns, 56 B | 582 ns, 448 B |
| [PubSub](https://github.com/upta/pubsub) 4.0.2 | 167 ns, 424 B | 444 ns, 1376 B | 2984 ns, 3840 B |

Measured with CrossChannel 3.5.0 (its code is the same as 3.6.0), .NET 11.0.1, and a Core i9-13900K.

- A subscription allocates the link (48 bytes), and a weak reference if you use one. The first subscription of a key also allocates its channel.
- Sending allocates nothing for `void` methods, for `Task` methods if all receivers complete synchronously, and for `RadioResult<T>` methods if at most one receiver returns a value. Two or more values need an array.

### Upgrading

Rebuild your project after updating the package, so that the generated code matches the library.

Several public names changed in version 3.0, for example `RadioClass` to `LocalRadio`, and `TryGetSingleResult` to `TryGetFirst`. See [CrossChannel Name Changes](https://github.com/archi-Doc/CrossChannel/blob/main/doc/CrossChannel%20Name%20Changes.md) for the full list.

### Development

See [Development](https://github.com/archi-Doc/CrossChannel/blob/main/doc/Development.md) for building, testing, the generated code, and all benchmark results.

### License

[MIT](https://github.com/archi-Doc/CrossChannel/blob/main/LICENSE). The licenses of the included software are in [LICENSE.Full.md](https://github.com/archi-Doc/CrossChannel/blob/main/LICENSE.Full.md).



```csharp
ulong hkr = 3055952910;
while (true)
{
    var r = CrossChannel.Radio.Send<ITaichi>().Message(hkr++, "生きている人、いますか？");
    if (r.TryGetFirst(out _)) break;
}
```
