// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Linq;
using System.Threading.Tasks;
using CrossChannel;
using Xunit;

namespace XUnitTest;

[RadioService]
public interface IAllocationService : IRadioService
{
    void Run();

    Task RunAsync();

    RadioResult<int> Get();

    Task<RadioResult<int>> GetAsync();
}

/// <summary>
/// Allocates nothing by itself.
/// </summary>
public class AllocationService : IAllocationService
{
    private static readonly Task<RadioResult<int>> ResultTask = Task.FromResult(new RadioResult<int>(1));

    private readonly bool responds;

    public AllocationService(bool responds) => this.responds = responds;

    void IAllocationService.Run()
    {
    }

    Task IAllocationService.RunAsync() => Task.CompletedTask;

    RadioResult<int> IAllocationService.Get() => this.responds ? new(1) : default;

    Task<RadioResult<int>> IAllocationService.GetAsync() => this.responds ? ResultTask : RadioTask.GetEmptyResultTask<int>();
}

/// <summary>
/// The deliveries which are documented not to allocate.
/// </summary>
public class AllocationTest
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    public void SendingDoesNotAllocate(int receivers)
    {
        var radio = new LocalRadio();
        var services = Enumerable.Range(0, receivers).Select(x => new AllocationService(x == 0)).ToArray(); // At most one of them returns a value.
        for (var i = 0; i < receivers; i++)
        {
            radio.Open<IAllocationService>(services[i], i % 2 == 1).IsNotNull(); // Strong and weak links.
            radio.OpenWithKey<IAllocationService, int>(services[i], 1).IsNotNull();
            radio.OpenWithKey<IAllocationService, string>(services[i], "1").IsNotNull();
        }

        AssertNoAllocation(() => radio.Send<IAllocationService>().Run());
        AssertNoAllocation(() => radio.Send<IAllocationService>().RunAsync());
        AssertNoAllocation(() => radio.Send<IAllocationService>().Get());

        AssertNoAllocation(() => radio.SendWithKey<IAllocationService, int>(1).Run());
        AssertNoAllocation(() => radio.SendWithKey<IAllocationService, int>(2).Run()); // No channel.
        AssertNoAllocation(() => radio.SendWithKey<IAllocationService, string>("1").Run());
        AssertNoAllocation(() => radio.SendWithKey<IAllocationService, long>(1).Run()); // No map.
        AssertNoAllocation(() => radio.TryGetChannelWithKey<IAllocationService, int>(1, out _));

        if (receivers < 2)
        {// The task of a single receiver is passed through.
            AssertNoAllocation(() => radio.Send<IAllocationService>().GetAsync());
        }

        GC.KeepAlive(services);
    }

    /// <summary>
    /// Passes if any of several attempts allocates nothing, since the runtime itself may occasionally allocate on this thread.
    /// </summary>
    private static void AssertNoAllocation(Action action)
    {
        var allocated = Enumerable.Range(0, 5).Select(_ => Measure()).ToArray();
        Assert.True(allocated.Contains(0), $"Allocated bytes: {string.Join(", ", allocated)}");

        long Measure()
        {
            action(); // The first call may initialize something.
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                action();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
}
