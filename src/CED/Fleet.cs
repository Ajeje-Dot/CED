using Torpedia;

namespace CED;

/// <summary>
/// The consoles, or the bays, of the player's vessel, oldest first. A thing joins when it is loaded with
/// the vessel, or when it runs its first frame: the copies the game makes for its menus and for the cursor do neither.
/// </summary>
internal sealed class Fleet<T> where T : Device
{
    private readonly List<T> _things = [];

    internal bool IsEmpty => _things.Count == 0;

    internal IEnumerable<T> Aboard
    {
        get
        {
            Submarine? vessel = GameManager.PlayerSubmarine;
            foreach (T thing in _things)
            {
                if (vessel is not null && !thing.IsDestroying && ReferenceEquals(thing.Parent, vessel))
                {
                    yield return thing;
                }
            }
        }
    }

    internal void Join(T thing)
    {
        if (!_things.Contains(thing) && thing.Parent is Submarine { IsPlayerSub: true })
        {
            _things.RemoveAll(old => old.IsDestroying || !ReferenceEquals(old.Parent, thing.Parent));
            _things.Add(thing);
            _things.Sort((a, b) => a.ReferenceId.CompareTo(b.ReferenceId));
        }
    }

    internal void Leave(T thing) => _things.Remove(thing);

    internal int IndexOf(T thing)
    {
        int index = 0;
        foreach (T one in Aboard)
        {
            if (ReferenceEquals(one, thing))
            {
                return index;
            }
            index++;
        }
        return -1;
    }

    internal T? At(int index)
    {
        foreach (T one in Aboard)
        {
            if (index-- == 0)
            {
                return one;
            }
        }
        return null;
    }
}
