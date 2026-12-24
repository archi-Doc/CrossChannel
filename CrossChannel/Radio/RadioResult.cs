// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Text;

namespace CrossChannel;

/// <summary>
/// The return value of a service method. A receiver returns zero or one value, and the sender gets the values of all receivers.
/// </summary>
/// <typeparam name="T">The type of the value.</typeparam>
/// <remarks>
/// <list type="bullet">
/// <item><description>Receiver: return <c>new(value)</c>, or <see langword="default"/> to return no value.</description></item>
/// <item><description><see langword="null"/> is a value too. Return it with <see cref="FromValue(T)"/>, not with <c>new(null)</c>, which does not compile or throws an exception.</description></item>
/// <item><description>Sender: get one value with <see cref="TryGetFirst(out T)"/>, or enumerate all values (<see langword="foreach"/> or LINQ).</description></item>
/// <item><description>The result is empty if there is no receiver, or if no receiver returned a value.</description></item>
/// <item><description>The order of the values is not guaranteed.</description></item>
/// <item><description>To return several values from one receiver, use a collection as <typeparamref name="T"/> (for example, <c>RadioResult&lt;int[]&gt;</c>).</description></item>
/// </list>
/// </remarks>
/// <example>
/// <code><![CDATA[
/// // Receiver
/// public RadioResult<int> Double(int x)
///     => new(x * 2);
///
/// // Sender
/// RadioResult<int> results = Radio.Send<ICalcService>().Double(2);
/// if (results.TryGetFirst(out var value))
/// {
///     Console.WriteLine(value); // The value of one receiver.
/// }
///
/// foreach (var x in results)
/// {
///     Console.WriteLine(x); // The value of each receiver.
/// }
/// ]]></code>
/// </example>
public readonly struct RadioResult<T> : IEnumerable, IEnumerable<T>, IEquatable<RadioResult<T>>
{
    // resultArray: null -> Empty, Length == 0 (Array.Empty<T>()) -> Single, Length > 1 -> Array.
    // A zero-length array is never stored as a real result, so it can safely be used as the "single" marker.
    private static readonly T[] SingleMarker = Array.Empty<T>();

    private readonly T result;
    private readonly T[]? resultArray;

    /// <summary>
    /// Initializes a new instance of the <see cref="RadioResult{T}"/> struct with one value. A receiver normally uses it as <c>return new(value);</c>.
    /// </summary>
    /// <param name="result">The value.</param>
    /// <remarks>
    /// Use <see cref="FromValue(T)"/> instead if the value is written as <see langword="null"/>, <see langword="default"/>, or <c>[]</c>,
    /// or if it is an array and <typeparamref name="T"/> is a type which arrays convert to (for example, <see cref="object"/>).
    /// Otherwise the call may not compile, or may use the constructor which takes an array of values (which throws an exception for <see langword="null"/>).
    /// </remarks>
    public RadioResult(T result)
    {
        this.result = result;
        this.resultArray = SingleMarker;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RadioResult{T}"/> struct with several values. An empty array gives an empty result.
    /// </summary>
    /// <param name="results">The values. An array with two or more elements is not copied, so do not modify it afterwards.</param>
    /// <exception cref="ArgumentNullException"><paramref name="results"/> is null.</exception>
    /// <remarks>
    /// Receivers should not use it, because the sender normally gets only the first value of each receiver.
    /// To return an array as one value, use an array type as <typeparamref name="T"/>.
    /// </remarks>
    public RadioResult(T[] results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (results.Length == 0)
        {
            this.result = default!;
            this.resultArray = null;
        }
        else if (results.Length == 1)
        {
            this.result = results[0];
            this.resultArray = SingleMarker;
        }
        else
        {
            this.result = default!;
            this.resultArray = results;
        }
    }

    /// <summary>
    /// Gets a result without a value. It is the same as <see langword="default"/>.
    /// </summary>
    public static RadioResult<T> Empty => default;

    /// <summary>
    /// Gets a value indicating whether the result has no value: there was no receiver, or no receiver returned a value.
    /// </summary>
    [MemberNotNullWhen(false, nameof(resultArray))]
    public bool IsEmpty => this.resultArray is null;

    /// <summary>
    /// Gets the number of values. It is the number of receivers which returned a value.
    /// </summary>
    public int Count => this.resultArray is null ? 0 : (this.resultArray.Length == 0 ? 1 : this.resultArray.Length);

    /// <summary>
    /// Creates a result with one value. Unlike <c>new(value)</c>, it never treats the value as an array of values.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The result with one value.</returns>
    /// <remarks>
    /// It is needed only in these cases:
    /// <list type="bullet">
    /// <item><description>
    /// The value is written as <see langword="null"/>, <see langword="default"/>, or <c>[]</c>. For example, <c>new(null)</c> does not compile for <c>RadioResult&lt;string?&gt;</c>.
    /// </description></item>
    /// <item><description>
    /// The value is an array, and <typeparamref name="T"/> is a type which arrays convert to, such as <see cref="object"/>, <see cref="Array"/>, or <see cref="IEnumerable"/>.
    /// For example, <c>new RadioResult&lt;object&gt;(new string[] { "a", "b" })</c> has two values, but <c>RadioResult&lt;object&gt;.FromValue(new string[] { "a", "b" })</c> has one.
    /// </description></item>
    /// </list>
    /// </remarks>
    public static RadioResult<T> FromValue(T value)
        => new RadioResult<T>(value);

    /// <summary>
    /// Creates a result with several values. An empty array gives an empty result.
    /// </summary>
    /// <param name="results">The values. An array with two or more elements is not copied, so do not modify it afterwards.</param>
    /// <returns>The result with the values of the array.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="results"/> is null.</exception>
    public static RadioResult<T> FromArray(T[] results)
        => new RadioResult<T>(results);

    /// <summary>
    /// Gets the first value, if there is one. Use it when one receiver is expected, and enumerate the result to get the values of all receivers.
    /// </summary>
    /// <param name="result">When this method returns, contains the first value, or the default value of <typeparamref name="T"/> if the result is empty.</param>
    /// <returns><see langword="true"/> if there is a value; <see langword="false"/> if the result is empty.</returns>
    public bool TryGetFirst([MaybeNullWhen(false)] out T result)
    {
        if (this.resultArray is null)
        {
            result = default!;
            return false;
        }
        else if (this.resultArray.Length == 0)
        {
            result = this.result;
            return true;
        }
        else
        {
            result = this.resultArray[0];
            return true;
        }
    }

    /// <summary>
    /// Determines whether two results have equal values in the same order. The values are compared with <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    /// <param name="other">The other result.</param>
    /// <returns><see langword="true"/> if the results are equal; otherwise, <see langword="false"/>.</returns>
    public bool Equals(RadioResult<T> other)
    {
        if (this.resultArray is null)
        {// 0: Empty
            return other.resultArray is null;
        }
        else if (this.resultArray.Length == 0)
        {// 1: Single
            return other.resultArray is { Length: 0 } &&
                EqualityComparer<T>.Default.Equals(this.result, other.result);
        }
        else
        {// >1: Array
            // ReadOnlySpan<T>(T[]) has no array covariance check, unlike Span<T> (AsSpan throws for a string[] stored as object[]).
            return other.resultArray is { Length: > 1 } &&
                new ReadOnlySpan<T>(this.resultArray).SequenceEqual(new ReadOnlySpan<T>(other.resultArray));
        }
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
        => obj is RadioResult<T> other && this.Equals(other);

    /// <summary>
    /// Determines whether two results have equal values in the same order.
    /// </summary>
    /// <param name="left">The first result.</param>
    /// <param name="right">The second result.</param>
    /// <returns><see langword="true"/> if the results are equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(RadioResult<T> left, RadioResult<T> right) => left.Equals(right);

    /// <summary>
    /// Determines whether two results have different values, or the same values in a different order.
    /// </summary>
    /// <param name="left">The first result.</param>
    /// <param name="right">The second result.</param>
    /// <returns><see langword="true"/> if the results are different; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(RadioResult<T> left, RadioResult<T> right) => !left.Equals(right);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        if (this.resultArray is null)
        {// 0: Empty
            return 0;
        }
        else if (this.resultArray.Length == 0)
        {// 1: Single
            return this.result is null ? 0 : EqualityComparer<T>.Default.GetHashCode(this.result);
        }
        else
        {// >1: Array
            var hash = default(HashCode);
            foreach (var item in this.resultArray)
            {
                hash.Add(item);
            }

            return hash.ToHashCode();
        }
    }

    /// <summary>
    /// Converts the values to text, such as <c>[1, 2]</c>. An empty result gives <c>[]</c>.
    /// </summary>
    /// <returns>The text.</returns>
    public override string ToString()
    {
        if (this.resultArray is null)
        {// 0: Empty
            return "[]";
        }
        else if (this.resultArray.Length == 0)
        {// 1: Single
            return $"[{this.result?.ToString()}]";
        }
        else
        {// >1: Array
            var sb = new StringBuilder();
            sb.Append('[');
            for (var i = 0; i < this.resultArray.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(this.resultArray[i]?.ToString());
            }

            sb.Append(']');
            return sb.ToString();
        }
    }

    #region Enumerator

    /// <summary>
    /// Gets an enumerator over the values, so that <see langword="foreach"/> can be used without an allocation.
    /// </summary>
    /// <returns>The enumerator.</returns>
    public Enumerator GetEnumerator() => new Enumerator(this);

    /// <inheritdoc/>
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    /// <summary>
    /// Enumerates the values of a <see cref="RadioResult{T}"/>. Use <see langword="foreach"/> instead of using it directly.
    /// </summary>
    public struct Enumerator : IEnumerator<T>, IEnumerator
    {
        private RadioResult<T> result;
        private int index;
        private int total;
        private T? current;

        internal Enumerator(RadioResult<T> result)
        {
            this.result = result;
            this.index = 0;
            this.total = result.Count;
            this.current = default(T);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
        }

        /// <inheritdoc/>
        public bool MoveNext()
        {
            if (this.index >= this.total)
            {
                this.index = this.total + 1;
                this.current = default(T);
                return false;
            }

            this.current = this.total == 1 ? this.result.result : this.result.resultArray![this.index];
            this.index++;
            return true;
        }

        /// <inheritdoc/>
        public T Current => this.current!;

        /// <inheritdoc/>
        object IEnumerator.Current
        {
            get
            {
                if (this.index == 0 || this.index > this.total)
                {
                    throw new InvalidOperationException();
                }

                return this.Current!;
            }
        }

        /// <inheritdoc/>
        void IEnumerator.Reset()
        {
            this.index = 0;
            this.current = default(T);
        }
    }

    #endregion
}
