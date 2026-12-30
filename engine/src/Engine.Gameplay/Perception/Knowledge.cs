using Engine.Simulation;

namespace Engine.Gameplay.Perception;

/// <summary>Whether an observation established that the subject is there or that it is not.</summary>
public enum KnowledgePresence : byte
{
    /// <summary>Positively observed not to be where or as previously known. Not the same as not detecting it.</summary>
    Absent = 1,
    Present = 2,
}

/// <summary>
/// One retained piece of game knowledge: the typed facts, when they were observed, how much the source is
/// trusted and whether the subject was there. It is the value of an ordinary relationship from whoever knows
/// to a game-owned subject identifier; there is no other knowledge storage.
/// </summary>
/// <param name="Fact">
/// The game's facts. Its <see cref="IComparable{T}.CompareTo"/> decides between different facts of one instant
/// and precedence, so it returns 0 only for facts that are interchangeable.
/// </param>
/// <param name="ObservedAt">The instant the facts were captured, which may be before they are acquired.</param>
/// <param name="Precedence">Authored rank of the source, such as sight over hearing; higher wins a tie in time.</param>
public readonly record struct Known<TFact>(TFact Fact, SimulationInstant ObservedAt, byte Precedence, KnowledgePresence Presence)
    where TFact : unmanaged, IComparable<TFact>
{
    /// <summary>
    /// Positive when this supersedes <paramref name="other"/>: later, else higher precedence, else presence
    /// over absence, else the greater fact. A total order, so the outcome never depends on arrival order.
    /// </summary>
    public int CompareWith(in Known<TFact> other)
    {
        var order = ObservedAt.Ticks.CompareTo(other.ObservedAt.Ticks);
        order = order != 0 ? order : Precedence.CompareTo(other.Precedence);
        order = order != 0 ? order : ((byte)Presence).CompareTo((byte)other.Presence);
        return order != 0 ? order : Fact.CompareTo(other.Fact);
    }
}

public enum Acquisition
{
    /// <summary>The subject was not known before.</summary>
    Added,

    /// <summary>The retained knowledge was superseded.</summary>
    Revised,

    /// <summary>The retained knowledge says the same.</summary>
    Unchanged,

    /// <summary>The retained knowledge is newer or takes precedence; nothing changed.</summary>
    Outdated,

    /// <summary>The recipient, or the observer contributing to a shared collection, no longer exists.</summary>
    RecipientGone,

    /// <summary>The observer is not currently a member of the collection; nothing changed.</summary>
    NotMember,
}

/// <summary>
/// Revision of knowledge held in relationship stores. It validates who receives, never the subject: facts
/// captured while a subject existed can be acquired after it is gone, and its liveness is never read. Run
/// inside an atomic scope when several acquisitions must hold together. The knowledge store needs a structure
/// claim, the membership store a read claim.
/// </summary>
public static class Knowledge
{
    /// <summary>Acquires into the recipient's own knowledge. The recipient must be alive.</summary>
    public static Acquisition Acquire<TSubject, TFact>(
        SimContext context,
        RelationshipStore<EntityId, TSubject, Known<TFact>> store,
        EntityId recipient,
        TSubject subject,
        in Known<TFact> observed)
        where TSubject : unmanaged, IEquatable<TSubject>
        where TFact : unmanaged, IComparable<TFact>
    {
        if (observed.ObservedAt > context.Now)
        {
            throw new SimulationException("knowledge.future", $"Facts observed at {observed.ObservedAt.Ticks} cannot be acquired at {context.Now.Ticks}.");
        }

        if (observed.Presence is not (KnowledgePresence.Present or KnowledgePresence.Absent))
        {
            throw new SimulationException("knowledge.presence", "An observation says present or absent.");
        }

        if (!context.IsAlive(recipient))
        {
            return Acquisition.RecipientGone;
        }

        var writer = context.Write(store);
        if (!writer.TryGet(recipient, subject, out var retained))
        {
            writer.Add(recipient, subject, in observed);
            return Acquisition.Added;
        }

        var order = observed.CompareWith(in retained);
        if (order <= 0)
        {
            return order == 0 ? Acquisition.Unchanged : Acquisition.Outdated;
        }

        writer.Set(recipient, subject, in observed);
        return Acquisition.Revised;
    }

    /// <summary>
    /// Contributes to a collection, such as a settlement's, that members read through their membership. The
    /// observer must be alive and a member now, and the collection alive.
    /// </summary>
    public static Acquisition Contribute<TSubject, TFact, TMembership>(
        SimContext context,
        RelationshipStore<EntityId, TSubject, Known<TFact>> shared,
        RelationshipStore<EntityId, EntityId, TMembership> membership,
        EntityId observer,
        EntityId collection,
        TSubject subject,
        in Known<TFact> observed)
        where TSubject : unmanaged, IEquatable<TSubject>
        where TFact : unmanaged, IComparable<TFact>
        where TMembership : unmanaged
    {
        if (!context.IsAlive(observer))
        {
            return Acquisition.RecipientGone;
        }

        return context.Read(membership).Contains(observer, collection)
            ? Acquire(context, shared, collection, subject, in observed)
            : Acquisition.NotMember;
    }
}
