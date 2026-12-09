using System.Runtime.InteropServices;

namespace Aurelia.App;

internal class PlaybackQueue<T>(T[] tracks, int selected) where T : class
{
    private readonly List<int> _history = selected < 0 ? [] : [selected];
    private readonly List<int> _remaining = selected < 0 ? [] : [.. Enumerable.Range(selected + 1, tracks.Length - selected - 1)];
    private int _position = selected < 0 ? -1 : 0;
    private bool _shuffle;

    public T[] Tracks { get; } = tracks;
    public T? Current => _position < 0 ? null : Tracks[_history[_position]];
    public int RemainingCount => _history.Count - _position - 1 + _remaining.Count;
    public T[] GetUpcoming() => _history.Skip(_position + 1).Concat(_remaining).Select(index => Tracks[index]).ToArray();
    public T? Peek(bool previous) => GetIndex(previous) is { } index ? Tracks[index] : null;

    private int? GetIndex(bool previous)
    {
        if (_position < 0) return null;
        if (previous)
        {
            if (_position > 0) return _history[_position - 1];
            int first = _history[0];
            return _shuffle || first == 0 ? null : first - 1;
        }
        if (_position + 1 < _history.Count) return _history[_position + 1];
        return _remaining.Count == 0 ? null : _remaining[0];
    }

    public void Move(bool previous)
    {
        if (GetIndex(previous) is not { } index) return;
        if (previous)
        {
            if (_position > 0) _position--;
            else
            {
                _history.Insert(0, index);
                _remaining.Remove(index);
            }
        }
        else
        {
            _position++;
            if (_position == _history.Count)
            {
                _remaining.RemoveAt(0);
                _history.Add(index);
            }
        }
    }

    public void SetShuffle(bool enabled)
    {
        if (_shuffle == enabled || _position < 0) return;
        _shuffle = enabled;
        int first = enabled ? 0 : _history[_position] + 1;
        var visited = _history.ToHashSet();
        _remaining.Clear();
        _remaining.AddRange(Enumerable.Range(first, Tracks.Length - first).Where(index => !visited.Contains(index)));
        if (enabled) Random.Shared.Shuffle(CollectionsMarshal.AsSpan(_remaining));
    }
}
