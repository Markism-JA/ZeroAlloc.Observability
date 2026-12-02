using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Observability.Generators.Models;

/// <summary>
/// An immutable, value-equatable array wrapper designed for Roslyn incremental generator models.
/// Ensures incremental pipelines do not re-run when collections contain identical elements.
/// </summary>
public readonly struct EquatableArray<T>(T[] array) : IEquatable<EquatableArray<T>>, IEnumerable<T>
    where T : IEquatable<T>
{
    public static readonly EquatableArray<T> Empty = new([]);

    private readonly T[]? _array = array;

    public int Length => _array?.Length ?? 0;

    public bool IsEmpty => _array == null || _array.Length == 0;

    public T this[int index]
    {
        get
        {
            if (_array == null)
                throw new IndexOutOfRangeException();
            return _array[index];
        }
    }

    public bool Equals(EquatableArray<T> other)
    {
        if (ReferenceEquals(_array, other._array))
            return true;

        if (_array == null || other._array == null)
            return _array == null && other._array == null;

        if (_array.Length != other._array.Length)
            return false;

        for (int i = 0; i < _array.Length; i++)
        {
            if (!_array[i].Equals(other._array[i]))
                return false;
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        if (_array == null)
            return 0;
        unchecked
        {
            int hash = (int)2166136261;
            for (int i = 0; i < _array.Length; i++)
            {
                hash = (hash * 16777619) ^ (_array[i]?.GetHashCode() ?? 0);
            }
            return hash;
        }
    }

    public static bool operator ==(EquatableArray<T> left, EquatableArray<T> right) =>
        left.Equals(right);

    public static bool operator !=(EquatableArray<T> left, EquatableArray<T> right) =>
        !left.Equals(right);

    public Enumerator GetEnumerator() => new(_array ?? Array.Empty<T>());

    IEnumerator<T> IEnumerable<T>.GetEnumerator() =>
        ((IEnumerable<T>)(_array ?? Array.Empty<T>())).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() =>
        ((IEnumerable)(_array ?? Array.Empty<T>())).GetEnumerator();

    public struct Enumerator
    {
        private readonly T[] _array;
        private int _index;

        internal Enumerator(T[] array)
        {
            _array = array;
            _index = -1;
        }

        public bool MoveNext()
        {
            int newIndex = _index + 1;
            if (newIndex < _array.Length)
            {
                _index = newIndex;
                return true;
            }
            return false;
        }

        public readonly T Current => _array[_index];
    }
}

public static class EquatableArrayExtensions
{
    public static EquatableArray<T> ToEquatableArray<T>(this IEnumerable<T> source)
        where T : IEquatable<T>
    {
        return new EquatableArray<T>(source.ToArray());
    }
}
