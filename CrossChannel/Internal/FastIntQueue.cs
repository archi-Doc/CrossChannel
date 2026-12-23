// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Diagnostics;

namespace CrossChannel;

/// <summary>
/// A FIFO queue of free slot indices, used by the link list of <see cref="Channel{TService}"/>.<br/>
/// It never grows on Enqueue. The caller keeps the queue within its capacity (the free and the used slots add up to the capacity).
/// </summary>
internal sealed class FastIntQueue
{
    private readonly int[] array;
    private int head;
    private int tail;
    private int size;

    public FastIntQueue(int capacity)
    {
        Debug.Assert(capacity >= 0, "The capacity must not be negative.");
        this.array = new int[capacity];
    }

    public int Count => this.size;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Enqueue(int item)
    {
        Debug.Assert(this.size < this.array.Length, "Queue is full.");
        this.array[this.tail] = item;
        this.size++;
        this.tail++;
        if (this.tail == this.array.Length)
        {
            this.tail = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Dequeue()
    {
        Debug.Assert(this.size > 0, "Queue is empty.");
        var removed = this.array[this.head];
        this.size--;

        this.head++;
        if (this.head == this.array.Length)
        {
            this.head = 0;
        }

        return removed;
    }

    /// <summary>
    /// Discards all items.
    /// </summary>
    public void Clear()
    {
        this.head = 0;
        this.tail = 0;
        this.size = 0;
    }
}
