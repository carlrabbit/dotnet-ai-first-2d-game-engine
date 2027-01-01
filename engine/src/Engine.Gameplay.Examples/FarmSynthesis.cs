using System.Collections.Immutable;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Farm-Punk reference composition. Its policies (inputs are spent at start, a blocked output is lost, no
// removal while busy) are illustrations, not production game rules.

/// <summary>What one synthesizer run takes and gives.</summary>
public sealed record RecipeDefinition(
    string Name,
    DefinitionId<ResourceDefinition> Energy,
    long EnergyCost,
    DefinitionId<ResourceDefinition> Material,
    long MaterialCost,
    DefinitionId<ResourceDefinition> Product,
    long ProductAmount,
    SimulationDuration Duration) : IDefinition
{
    /// <summary>The domain validator of a recipe catalog.</summary>
    public static IEnumerable<string> Validate(RecipeDefinition recipe, DefinitionCatalog<ResourceDefinition> resources)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(resources);
        if (!resources.Contains(recipe.Energy))
        {
            yield return "energy is not a known resource";
        }

        if (!resources.Contains(recipe.Material))
        {
            yield return "material is not a known resource";
        }

        if (!resources.Contains(recipe.Product))
        {
            yield return "product is not a known resource";
        }

        if (recipe.EnergyCost < 0 || recipe.MaterialCost < 0 || recipe.ProductAmount <= 0)
        {
            yield return "costs are not negative and the product amount is positive";
        }

        if (recipe.Duration <= SimulationDuration.Zero)
        {
            yield return "the duration is positive";
        }
    }
}

public enum SynthesisOutcome
{
    None,
    Running,
    Completed,
    Cancelled,

    /// <summary>The run finished but the output could not take the product, which is lost.</summary>
    OutputBlocked,
}

/// <summary>Individual state of one synthesizer. Busy exactly while <see cref="Pending"/> names its completion.</summary>
public readonly record struct Synthesizer(DefinitionId<RecipeDefinition> Recipe, RequestHandle Pending, SynthesisOutcome Last, long Completed)
{
    public bool IsBusy => !Pending.IsNone;
}

/// <summary>
/// The answer to "could it start now?". A feasible estimate promises the start under unchanged state, not the
/// completion: the output is checked again when the run ends.
/// </summary>
/// <param name="Blocker">Null when a start would be accepted now.</param>
public readonly record struct SynthesisEstimate(
    string? Blocker,
    DefinitionId<ResourceDefinition> Product,
    long ProductAmount,
    SimulationDuration Duration)
{
    public bool CanStart => Blocker is null;
}

public readonly record struct AttachSynthesizer(EntityId Id, DefinitionId<RecipeDefinition> Recipe);

public readonly record struct Restock(EntityId Depot, EntityId Machine, long Energy, long Material);

public static class SynthesisRejection
{
    public const string UnknownRecipe = "synthesis.unknown-recipe";
    public const string NoSynthesizer = "synthesis.not-applicable";
    public const string AlreadyAttached = "synthesis.already-attached";
    public const string MissingEnergy = "synthesis.missing-energy-store";
    public const string MissingMaterial = "synthesis.missing-material-store";
    public const string MissingProduct = "synthesis.missing-product-store";
    public const string Busy = "synthesis.busy";
    public const string Idle = "synthesis.idle";
    public const string Stale = "synthesis.stale";
}

public sealed class FarmSynthesis
{
    public FarmSynthesis(
        SimulationCoordinator clock,
        DefinitionCatalog<ResourceDefinition> resources,
        DefinitionCatalog<RecipeDefinition> recipes,
        SynthesisReceipts? receipts = null,
        IReservoirOperations? reservoirs = null)
    {
        _reservoirs = reservoirs ?? Quantities.Plain;
        _receipts = receipts;
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(recipes);
        Resources = resources;
        Recipes = recipes;
        var world = clock.World;
        Energy = Reservoir.Register(world, "energy");
        Material = Reservoir.Register(world, "material");
        Product = Reservoir.Register(world, "product");
        Synthesizers = world.RegisterComponent<Synthesizer>("synthesizer");
        Completions = clock.RegisterRequests<EntityId>("synthesis-completion");

        ConsumeEnergy = _reservoirs.Consume("energy.consume", Energy);
        ConsumeMaterial = _reservoirs.Consume("material.consume", Material);
        ProduceProduct = _reservoirs.Produce("product.produce", Product);
        TransferEnergy = _reservoirs.Transfer("energy.transfer", Energy, Energy);
        TransferMaterial = _reservoirs.Transfer("material.transfer", Material, Material);
        Restocking = Composed.Atomic<Restock>(
            "synthesis.restock",
            AccessSet.Union(TransferEnergy.Access, TransferMaterial.Access),
            RestockBody);

        var reads = AccessSet.Of(Access.Read(Synthesizers), Access.Read(Energy), Access.Read(Material), Access.Read(Product));
        HoldsQuantity = Operation.Define<EntityId, bool>(
            "quantity.held",
            AccessSet.Of(Access.Read(Energy), Access.Read(Material), Access.Read(Product)),
            (context, id) => context.Read(Energy).Has(id) || context.Read(Material).Has(id) || context.Read(Product).Has(id));
        Transferable = Operation.Define<(EntityId From, EntityId To), bool>(
            "quantity.transferable",
            AccessSet.Of(Access.Read(Energy), Access.Read(Material)),
            (context, pair) => Compatible(context.Read(Energy), pair) || Compatible(context.Read(Material), pair));
        Restockable = Operation.Define<(EntityId Depot, EntityId Machine), bool>(
            "synthesis.restockable",
            Transferable.Access,
            (context, pair) => Compatible(context.Read(Energy), pair) && Compatible(context.Read(Material), pair));
        Applicable = Operation.Define<EntityId, bool>(
            "synthesis.applicable",
            AccessSet.Of(Access.Read(Synthesizers)),
            (context, id) => context.Read(Synthesizers).Has(id));
        Estimate = Operation.Define<EntityId, SynthesisEstimate>("synthesis.estimate", reads, EstimateBody);

        Attach = Composed.Atomic<AttachSynthesizer>(
            "synthesis.attach",
            AccessSet.Of(Access.Structure(Synthesizers), Access.Read(Energy), Access.Read(Material), Access.Read(Product)),
            AttachBody);
        Detach = Composed.Atomic<EntityId>("synthesis.detach", AccessSet.Of(Access.Structure(Synthesizers)), DetachBody);
        Start = Composed.Atomic<EntityId>(
            "synthesis.start",
            AccessSet.Union(
                ConsumeEnergy.Access,
                ConsumeMaterial.Access,
                reads,
                AccessSet.Of(Access.Write(Synthesizers), Access.Structure(Completions))),
            StartBody);
        Cancel = Composed.Atomic<EntityId>(
            "synthesis.cancel",
            AccessSet.Union(AccessSet.Of(Access.Write(Synthesizers), Access.Structure(Completions)), receipts?.Access ?? AccessSet.None),
            CancelBody);
        Complete = Composed.Atomic<EntityId>(
            "synthesis.complete",
            AccessSet.Union(
                ProduceProduct.Access,
                _reservoirs.FeasibilityAccess(Product),
                AccessSet.Of(Access.Write(Synthesizers)),
                receipts?.Access ?? AccessSet.None),
            CompleteBody);
        clock.Handle(Completions, Complete);
    }

    private readonly SynthesisReceipts? _receipts;
    private readonly IReservoirOperations _reservoirs;

    public DefinitionCatalog<ResourceDefinition> Resources { get; }

    public DefinitionCatalog<RecipeDefinition> Recipes { get; }

    public ComponentStore<Reservoir> Energy { get; }

    public ComponentStore<Reservoir> Material { get; }

    public ComponentStore<Reservoir> Product { get; }

    public ComponentStore<Synthesizer> Synthesizers { get; }

    public RequestQueue<EntityId> Completions { get; }

    public Operation<QuantityChange, CommitResult> ConsumeEnergy { get; }

    public Operation<QuantityChange, CommitResult> ConsumeMaterial { get; }

    public Operation<QuantityChange, CommitResult> ProduceProduct { get; }

    public Operation<QuantityTransfer, CommitResult> TransferEnergy { get; }

    public Operation<QuantityTransfer, CommitResult> TransferMaterial { get; }

    public Operation<Restock, CommitResult> Restocking { get; }

    public Operation<EntityId, bool> HoldsQuantity { get; }

    public Operation<(EntityId From, EntityId To), bool> Transferable { get; }

    public Operation<(EntityId Depot, EntityId Machine), bool> Restockable { get; }

    public Operation<EntityId, bool> Applicable { get; }

    public Operation<EntityId, SynthesisEstimate> Estimate { get; }

    public Operation<AttachSynthesizer, CommitResult> Attach { get; }

    public Operation<EntityId, CommitResult> Detach { get; }

    public Operation<EntityId, CommitResult> Start { get; }

    public Operation<EntityId, CommitResult> Cancel { get; }

    public Operation<EntityId, CommitResult> Complete { get; }

    /// <summary>
    /// Declares the reservoirs, synthesizers, completions and recipe catalog. The game names the resources.
    /// </summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Definitions("synthesis-recipes", Recipes);
        save.Saved(Energy);
        save.Saved(Material);
        save.Saved(Product);
        save.Saved(Synthesizers);
        save.Saved(Completions);
    }

    public void Describe(CapabilityCatalog.Registration catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        catalog.Capability("quantity.consume", "Take or add an amount of one resource in one reservoir.", c => c
            .Applies(HoldsQuantity, "The entity holds a reservoir; each command also needs its own store and resource.")
            .Configured("ResourceDefinition.Unit", "Reservoir.Capacity")
            .Guarantees("Amount stays within 0..Capacity.", "A refusal changes nothing.")
            .Command(ConsumeEnergy, "Take energy.", QuantityRejection.Missing, QuantityRejection.Negative, QuantityRejection.Incompatible, QuantityRejection.Insufficient)
            .Command(ConsumeMaterial, "Take material.", QuantityRejection.Missing, QuantityRejection.Negative, QuantityRejection.Incompatible, QuantityRejection.Insufficient)
            .Command(ProduceProduct, "Add product.", QuantityRejection.Missing, QuantityRejection.Negative, QuantityRejection.Incompatible, QuantityRejection.Capacity)
            .Example("new QuantityChange(machine, energy, 40)")
            .TestedBy("QuantityTests.QuantitiesAreConservedAndBounded"));
        catalog.Capability("quantity.transfer", "Move an amount between two reservoirs of the same resource.", c => c
            .Applies(Transferable, "Both entities hold reservoirs of one resource in the energy or the material store.")
            .Configured("Reservoir.Capacity")
            .Guarantees("The total is conserved.", "Capacity and overflow safe.", "All or nothing.")
            .Command(TransferEnergy, "Move energy.", QuantityRejection.Missing, QuantityRejection.Negative, QuantityRejection.Incompatible, QuantityRejection.Insufficient, QuantityRejection.Capacity)
            .Command(TransferMaterial, "Move material.", QuantityRejection.Missing, QuantityRejection.Negative, QuantityRejection.Incompatible, QuantityRejection.Insufficient, QuantityRejection.Capacity)
            .Example("new QuantityTransfer(depot, machine, 40)")
            .TestedBy("QuantityTests.CompetingTransfersNeverOverdraw"));
        catalog.Capability("farm.restock", "Supply a machine with energy and material in one step.", c => c
            .Applies(Restockable, "Depot and machine hold compatible energy and material reservoirs.")
            .Requires("quantity.transfer")
            .Guarantees("Both transfers are published together or neither is.")
            .Command(Restocking, "Transfer energy, then material.", QuantityRejection.Insufficient, QuantityRejection.Capacity, QuantityRejection.Missing, QuantityRejection.Incompatible)
            .Example("new Restock(depot, machine, Energy: 100, Material: 20)")
            .TestedBy("QuantityTests.ALateRefusalUndoesTheStagedTransfer"));
        catalog.Capability("farm.synthesis", "Turn energy and material into a product after a delay.", c => c
            .Applies(Applicable, "The entity has a synthesizer component. Applicable does not mean it can start now.")
            .Requires("quantity.consume")
            .Configured("RecipeDefinition", "Reservoir capacities")
            .Guarantees(
                "Inputs are spent at start; there is no refund.",
                "One start completes at most once; a cancelled, replaced or destroyed run has no effect.",
                "A commit of completion is not success: read Synthesizer.Last.")
            .Query(Estimate, "Read only start feasibility, output and duration. Completion stays conditional on output room.")
            .Command(Attach, "Add the synthesizer to an entity that already has all three reservoirs.", SynthesisRejection.UnknownRecipe, SynthesisRejection.AlreadyAttached, SynthesisRejection.MissingEnergy, SynthesisRejection.MissingMaterial, SynthesisRejection.MissingProduct, QuantityRejection.Incompatible)
            .Command(Detach, "Remove an idle synthesizer; its reservoirs stay.", SynthesisRejection.NoSynthesizer, SynthesisRejection.Busy)
            .Command(Start, "Spend the inputs and schedule the completion.", SynthesisRejection.NoSynthesizer, SynthesisRejection.Busy, QuantityRejection.Insufficient, QuantityRejection.Capacity, QuantityRejection.Incompatible)
            .Command(Cancel, "Stop the running synthesis.", SynthesisRejection.NoSynthesizer, SynthesisRejection.Idle)
            .Command(Complete, "Handler of synthesis-completion; refuses anything but the pending request.", SynthesisRejection.Stale)
            .Example("clock.Execute(synthesis.Start, machine); clock.AdvanceBy(recipe.Duration)")
            .TestedBy("SynthesisTests.AStartCompletesExactlyOnce", "SynthesisTests.StaleCompletionsHaveNoEffect"));
    }

    private static bool Compatible(ComponentReader<Reservoir> store, (EntityId A, EntityId B) pair) =>
        store.TryGet(pair.A, out var a) && store.TryGet(pair.B, out var b) && a.Resource == b.Resource;

    private Decision RestockBody(SimContext context, Restock restock)
    {
        var energy = TransferEnergy.Invoke(context, new QuantityTransfer(restock.Depot, restock.Machine, restock.Energy));
        if (!energy.Succeeded())
        {
            return Decision.Reject(energy.Reason!);
        }

        // A refusal here also undoes the energy staged above.
        var material = TransferMaterial.Invoke(context, new QuantityTransfer(restock.Depot, restock.Machine, restock.Material));
        return material.Succeeded() ? Decision.Commit : Decision.Reject(material.Reason!);
    }

    /// <summary>The one calculation behind the estimate and the start.</summary>
    private string? Blocker(RecipeDefinition recipe, in Synthesizer state, in Reservoir energy, in Reservoir material, in Reservoir product) =>
        state.IsBusy
            ? SynthesisRejection.Busy
            : energy.CanTake(recipe.Energy, recipe.EnergyCost)
                ?? material.CanTake(recipe.Material, recipe.MaterialCost)
                ?? product.CanAccept(recipe.Product, recipe.ProductAmount);

    private SynthesisEstimate EstimateBody(SimContext context, EntityId id)
    {
        if (!context.Read(Synthesizers).TryGet(id, out var state))
        {
            return new(SynthesisRejection.NoSynthesizer, default, 0, default);
        }

        var recipe = Recipes[state.Recipe];
        var blocker =
            !context.Read(Energy).TryGet(id, out var energy) ? SynthesisRejection.MissingEnergy
            : !context.Read(Material).TryGet(id, out var material) ? SynthesisRejection.MissingMaterial
            : !context.Read(Product).TryGet(id, out var product) ? SynthesisRejection.MissingProduct
            : Blocker(recipe, in state, in energy, in material, in product);
        return new(blocker, recipe.Product, recipe.ProductAmount, recipe.Duration);
    }

    private Decision AttachBody(SimContext context, AttachSynthesizer args)
    {
        if (!Recipes.TryGet(args.Recipe, out var recipe))
        {
            return Decision.Reject(SynthesisRejection.UnknownRecipe);
        }

        var synthesizers = context.Write(Synthesizers);
        if (synthesizers.Has(args.Id))
        {
            return Decision.Reject(SynthesisRejection.AlreadyAttached);
        }

        // Dependencies are diagnosed, never added.
        if (!context.Read(Energy).TryGet(args.Id, out var energy))
        {
            return Decision.Reject(SynthesisRejection.MissingEnergy);
        }

        if (!context.Read(Material).TryGet(args.Id, out var material))
        {
            return Decision.Reject(SynthesisRejection.MissingMaterial);
        }

        if (!context.Read(Product).TryGet(args.Id, out var product))
        {
            return Decision.Reject(SynthesisRejection.MissingProduct);
        }

        if (energy.Resource != recipe.Energy || material.Resource != recipe.Material || product.Resource != recipe.Product)
        {
            return Decision.Reject(QuantityRejection.Incompatible);
        }

        synthesizers.Add(args.Id, new Synthesizer(args.Recipe, default, SynthesisOutcome.None, 0));
        return Decision.Commit;
    }

    private Decision DetachBody(SimContext context, EntityId id)
    {
        var synthesizers = context.Write(Synthesizers);
        if (!synthesizers.TryGet(id, out var state))
        {
            return Decision.Reject(SynthesisRejection.NoSynthesizer);
        }

        if (state.IsBusy)
        {
            return Decision.Reject(SynthesisRejection.Busy);
        }

        synthesizers.Remove(id);
        return Decision.Commit;
    }

    private Decision StartBody(SimContext context, EntityId id)
    {
        var estimate = Estimate.Invoke(context, id);
        if (estimate.Blocker is { } blocker)
        {
            return Decision.Reject(blocker);
        }

        var synthesizers = context.Write(Synthesizers);
        var state = synthesizers.Get(id);
        var recipe = Recipes[state.Recipe];
        var energy = ConsumeEnergy.Invoke(context, new QuantityChange(id, recipe.Energy, recipe.EnergyCost));
        if (!energy.Succeeded())
        {
            return Decision.Reject(energy.Reason!);
        }

        var material = ConsumeMaterial.Invoke(context, new QuantityChange(id, recipe.Material, recipe.MaterialCost));
        if (!material.Succeeded())
        {
            return Decision.Reject(material.Reason!);
        }

        var pending = context.Write(Completions).ScheduleAfter(recipe.Duration, id);
        synthesizers.Set(id, state with { Pending = pending, Last = SynthesisOutcome.Running });
        return Decision.Commit;
    }

    private Decision CancelBody(SimContext context, EntityId id)
    {
        var synthesizers = context.Write(Synthesizers);
        if (!synthesizers.TryGet(id, out var state))
        {
            return Decision.Reject(SynthesisRejection.NoSynthesizer);
        }

        if (!state.IsBusy)
        {
            return Decision.Reject(SynthesisRejection.Idle);
        }

        // False when the completion was already dispatched: clearing Pending then makes it stale.
        context.Write(Completions).Cancel(state.Pending);
        _receipts?.Finished(context, id, state.Pending, SynthesisOutcome.Cancelled);
        synthesizers.Set(id, state with { Pending = default, Last = SynthesisOutcome.Cancelled });
        return Decision.Commit;
    }

    private Decision CompleteBody(SimContext context, EntityId id)
    {
        var synthesizers = context.Write(Synthesizers);

        // Only the request the machine is waiting for counts. A direct call has no request at all, and a
        // destroyed, detached or replaced machine does not hold this handle.
        if (context.Request.IsNone || !synthesizers.TryGet(id, out var state) || state.Pending != context.Request)
        {
            return Decision.Reject(SynthesisRejection.Stale);
        }

        var recipe = Recipes[state.Recipe];
        var outcome = SynthesisOutcome.OutputBlocked;
        var output = new QuantityChange(id, recipe.Product, recipe.ProductAmount);

        // Checked, not attempted: a refused nested production would refuse the whole completion.
        if (_reservoirs.CanProduce(context, Product, output) is null)
        {
            var produced = ProduceProduct.Invoke(context, output);
            if (!produced.Succeeded())
            {
                return Decision.Reject(produced.Reason!);
            }

            outcome = SynthesisOutcome.Completed;
        }

        // A blocked output is a normal end of the run: the cleanup must commit.
        _receipts?.Finished(context, id, state.Pending, outcome);
        synthesizers.Set(id, state with
        {
            Pending = default,
            Last = outcome,
            Completed = outcome == SynthesisOutcome.Completed ? state.Completed + 1 : state.Completed,
        });
        return Decision.Commit;
    }
}
