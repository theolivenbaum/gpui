using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Gpui;

/// <summary>Identifies an entity for the lifetime of the app. Ids are never reused.</summary>
public readonly record struct EntityId(ulong Value)
{
    public override string ToString() => $"EntityId({Value})";
}

/// <summary>
/// Liveness token shared by every strong handle to an entity. When the GC finds no strong
/// handle (and so no token) reachable, its finalizer queues the entity for release, which the
/// app performs on the main thread at its next effect flush.
/// </summary>
internal sealed class EntityToken(EntityId id, EntityMap map)
{
    public EntityId Id { get; } = id;

    ~EntityToken() => map.QueueRelease(Id);
}

internal sealed class EntitySlot(EntityId id, object state, Type type, EntityToken token)
{
    public EntityId Id { get; } = id;
    public object? State = state;
    public Type Type { get; } = type;
    public WeakReference<EntityToken> Token { get; } = new(token);
    public bool Leased;
    public object? Context;
}

/// <summary>Stores entity state. Single-threaded except for <see cref="QueueRelease"/>.</summary>
internal sealed class EntityMap
{
    private readonly Dictionary<EntityId, EntitySlot> _slots = [];
    private readonly ConcurrentQueue<EntityId> _released = new();
    private ulong _nextId = 1;

    public int Count => _slots.Count;

    public (EntitySlot Slot, EntityToken Token) Insert(object state)
    {
        var id = new EntityId(_nextId++);
        var token = new EntityToken(id, this);
        var slot = new EntitySlot(id, state, state.GetType(), token);
        _slots.Add(id, slot);
        return (slot, token);
    }

    public bool TryGet(EntityId id, [NotNullWhen(true)] out EntitySlot? slot) => _slots.TryGetValue(id, out slot);

    public EntitySlot Get(EntityId id) =>
        _slots.TryGetValue(id, out EntitySlot? slot) ? slot : throw new InvalidOperationException($"{id} was released.");

    public void QueueRelease(EntityId id) => _released.Enqueue(id);

    public bool HasPendingReleases => !_released.IsEmpty;

    public bool TryTakeReleased([NotNullWhen(true)] out EntitySlot? slot)
    {
        while (_released.TryDequeue(out EntityId id))
        {
            if (_slots.Remove(id, out slot))
            {
                return true;
            }
        }
        slot = null;
        return false;
    }

    public IEnumerable<EntitySlot> Slots => _slots.Values;
}

/// <summary>An untyped strong handle to an entity.</summary>
public readonly struct AnyEntity : IEquatable<AnyEntity>
{
    internal readonly EntityToken? Token;

    internal AnyEntity(EntityToken token, Type type)
    {
        Token = token;
        EntityType = type;
    }

    public EntityId Id => Token?.Id ?? throw new InvalidOperationException("Default AnyEntity.");

    public Type EntityType { get; }

    public bool Is<T>() => EntityType == typeof(T);

    public Entity<T> Downcast<T>() where T : class =>
        Is<T>() ? new Entity<T>(Token!) : throw new InvalidCastException($"Entity is {EntityType}, not {typeof(T)}.");

    public bool Equals(AnyEntity other) => ReferenceEquals(Token, other.Token);

    public override bool Equals(object? obj) => obj is AnyEntity other && Equals(other);

    public override int GetHashCode() => Token?.Id.GetHashCode() ?? 0;

    public static bool operator ==(AnyEntity a, AnyEntity b) => a.Equals(b);

    public static bool operator !=(AnyEntity a, AnyEntity b) => !a.Equals(b);
}

/// <summary>
/// A strong handle to an entity of type <typeparamref name="T"/> owned by an <see cref="App"/>.
/// The entity lives while any strong handle is reachable. Read and update it through the app:
/// <c>entity.Update(cx, (state, cx) =&gt; ...)</c>.
/// </summary>
public readonly struct Entity<T> : IEquatable<Entity<T>> where T : class
{
    internal readonly EntityToken Token;

    internal Entity(EntityToken token) => Token = token;

    public EntityId EntityId => Token.Id;

    public WeakEntity<T> Downgrade(AppContextBase cx) => new(Token.Id, cx.Core.Entities.Get(Token.Id).Token);

    public AnyEntity ToAny() => new(Token, typeof(T));

    public T Read(AppContextBase cx) => cx.Core.ReadEntity(this);

    /// <summary>Reads the entity's state with the app (GPUI's <c>Entity::read_with</c>).</summary>
    public TResult ReadWith<TResult>(AppContextBase cx, Func<T, App, TResult> read) => read(cx.Core.ReadEntity(this), cx.Core);

    public void Update(AppContextBase cx, Action<T, Context<T>> update) => cx.Core.UpdateEntity(this, update);

    public TResult Update<TResult>(AppContextBase cx, Func<T, Context<T>, TResult> update) => cx.Core.UpdateEntity(this, update);

    public bool Equals(Entity<T> other) => ReferenceEquals(Token, other.Token);

    public override bool Equals(object? obj) => obj is Entity<T> other && Equals(other);

    public override int GetHashCode() => Token.Id.GetHashCode();

    public static bool operator ==(Entity<T> a, Entity<T> b) => a.Equals(b);

    public static bool operator !=(Entity<T> a, Entity<T> b) => !a.Equals(b);

    public override string ToString() => $"Entity<{typeof(T).Name}>({Token.Id.Value})";
}

/// <summary>
/// A weak handle that doesn't keep the entity alive. Store these in callbacks and tasks owned by
/// entities, then <see cref="TryUpgrade"/> when the callback runs.
/// </summary>
public readonly struct WeakEntity<T> : IEquatable<WeakEntity<T>> where T : class
{
    private readonly WeakReference<EntityToken>? _token;

    internal WeakEntity(EntityId id, WeakReference<EntityToken> token)
    {
        EntityId = id;
        _token = token;
    }

    public EntityId EntityId { get; }

    public bool TryUpgrade(out Entity<T> entity)
    {
        if (_token is not null && _token.TryGetTarget(out EntityToken? token))
        {
            entity = new Entity<T>(token);
            return true;
        }
        entity = default;
        return false;
    }

    public Entity<T>? Upgrade() => TryUpgrade(out Entity<T> entity) ? entity : null;

    /// <summary>Updates the entity if it is still alive. Returns false if it was released.</summary>
    public bool Update(AppContextBase cx, Action<T, Context<T>> update)
    {
        if (!TryUpgrade(out Entity<T> entity))
        {
            return false;
        }
        entity.Update(cx, update);
        return true;
    }

    /// <summary>
    /// Updates the entity in its current window (the last window that drew it). Returns false if it
    /// was released or has no open window (GPUI's <c>update_in</c>).
    /// </summary>
    public bool UpdateIn(AppContextBase cx, Action<T, Window, Context<T>> update)
    {
        if (!TryUpgrade(out Entity<T> entity))
        {
            return false;
        }
        return cx.Core.WithWindow(EntityId, (window, app) => app.UpdateEntity(entity, (state, ecx) => update(state, window, ecx)));
    }

    public bool Equals(WeakEntity<T> other) => EntityId == other.EntityId;

    public override bool Equals(object? obj) => obj is WeakEntity<T> other && Equals(other);

    public override int GetHashCode() => EntityId.GetHashCode();

    public static bool operator ==(WeakEntity<T> a, WeakEntity<T> b) => a.Equals(b);

    public static bool operator !=(WeakEntity<T> a, WeakEntity<T> b) => !a.Equals(b);
}
