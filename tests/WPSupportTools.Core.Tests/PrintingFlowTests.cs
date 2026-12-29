using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Modules;
using WPSupportTools.Core.Modules.Printing.Correction;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Tests;

/// <summary>O fluxo completo "Corrigir problema de impressão", com a interface sem administrador.</summary>
public sealed class PrintingFlowTests : IDisposable
{
    private readonly FakePlatform _fake = new();
    private readonly FakeElevatedRunner _elevated = new();
    private readonly List<RunEvent> _events = [];

    public PrintingFlowTests() =>
        _fake.Queue.InstalledPrinters.UnionWith(["Samsung M408x Series", "ZDesigner TLP 2844"]);

    public void Dispose() => _fake.Dispose();

    private void AddStuckJob() =>
        _fake.Jobs.Add(new PrintJobInfo("Samsung M408x Series", PrintJobStatus.Error, _fake.Now));

    private Task<SequenceReport> RunAsync() =>
        new SequenceRunner(isElevated: false, _elevated)
            .RunAsync(PrintingFixSequence.Create(_fake.Build()), new DelegateRunEventSink(_events.Add));

    private static ProcedureOutcome[] Outcomes(SequenceReport report) => report.Results.Select(r => r.Outcome).ToArray();

    // Índices: 0 verificar fila, 1 cancelar, 2 parar, 3 limpar arquivos, 4 iniciar, 5 cancelar restantes,
    //          6 reconectar compartilhada, 7 conferir, 8 comunicação, 9 voltar para online, 10 conexão do TSPrint, 11 impressora A4 no TSPrint,
    //          12 verificar TSPrint, 13 abrir TSPrint, 14 conferir se ficou aberto.

    [Fact]
    public async Task Stuck_queue_cancels_jobs_and_restarts_spooler_with_a_single_elevation()
    {
        AddStuckJob();
        _fake.Jobs.Add(new PrintJobInfo("ZDesigner TLP 2844", PrintJobStatus.Printing, _fake.Now));

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal([[1, 2, 3, 4, 5]], _elevated.Requests);
        Assert.Equal(["Samsung M408x Series"], _fake.Queue.Cancelled);
        Assert.Equal(["stop Spooler", "start Spooler"], _fake.Services.Calls);
        Assert.Single(_fake.Jobs);   // a fila da etiquetadora não foi tocada
        Assert.Equal(
            [ProcedureOutcome.Success, ProcedureOutcome.Success, ProcedureOutcome.Success, ProcedureOutcome.Success,
             ProcedureOutcome.Success, ProcedureOutcome.Success, ProcedureOutcome.NotNeeded, ProcedureOutcome.Success,
             ProcedureOutcome.NotNeeded, ProcedureOutcome.NotNeeded,
             ProcedureOutcome.NotNeeded, ProcedureOutcome.NotNeeded, ProcedureOutcome.Success, ProcedureOutcome.NotNeeded,
             ProcedureOutcome.Success],
            Outcomes(report));
    }

    [Fact]
    public async Task Normal_queue_with_tsprint_open_changes_nothing_and_never_asks_for_admin()
    {
        _fake.Jobs.Add(new PrintJobInfo("Samsung M408x Series", PrintJobStatus.Printing, _fake.Now.AddMinutes(-5)));

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Empty(_elevated.Requests);
        Assert.Empty(_fake.Services.Calls);
        Assert.Empty(_fake.Queue.Cancelled);
        Assert.Empty(_fake.Processes.Started);
        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[13].Outcome);
    }

    [Fact]
    public async Task Normal_queue_with_tsprint_closed_tries_to_open_it()
    {
        _fake.Processes.TSPrintRunning = false;
        _fake.Processes.ExistingFiles.Add(Modules.Printing.PrintingConstants.TSPrintExecutablePath!);

        var report = await RunAsync();

        Assert.Empty(_elevated.Requests);
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(ProcedureOutcome.Success, report.Results[13].Outcome);
        Assert.Equal([@"C:\Rede_Unilab\TSPrint\TSPrint.exe"], _fake.Processes.Started);
    }

    [Fact]
    public async Task Denied_elevation_stops_the_flow_without_changes()
    {
        AddStuckJob();
        _elevated.Deny = true;

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.ElevationRequired, report.Outcome);
        Assert.Equal(1, report.FailedStepIndex);
        Assert.Empty(_fake.Services.Calls);
        Assert.Empty(_fake.Queue.Cancelled);
        Assert.Equal(ProcedureOutcome.Skipped, report.Results[7].Outcome);
    }

    [Fact]
    public async Task Failure_while_stopping_spooler_still_leaves_spooler_on()
    {
        AddStuckJob();
        _fake.Services.Spooler = FakeServices.Running() with { RunningDependents = ["Fax"] };

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(2, report.FailedStepIndex);
        Assert.Equal(ProcedureOutcome.Skipped, report.Results[3].Outcome);   // não apaga nada com o spooler ligado
        Assert.Equal(ProcedureOutcome.Success, report.Results[4].Outcome);
        Assert.Equal(ServiceState.Running, _fake.Services.Spooler!.State);
        Assert.Equal(ProcedureOutcome.Skipped, report.Results[7].Outcome);
    }

    [Fact]
    public async Task When_cancel_is_not_possible_the_cleanup_continues_like_the_technician_does()
    {
        _fake.Jobs.Add(new PrintJobInfo("Impressora removida", PrintJobStatus.Error, _fake.Now));

        var report = await RunAsync();

        Assert.Equal(ProcedureOutcome.Success, report.Results[1].Outcome);   // não interrompe
        // sobrou documento: reinicia mais uma vez, como o técnico faz pelo services.msc
        Assert.Equal(["stop Spooler", "start Spooler", "stop Spooler", "start Spooler"], _fake.Services.Calls);
        Assert.Equal(ServiceState.Running, _fake.Services.Spooler!.State);
        Assert.Equal(SequenceOutcome.Failed, report.Outcome);                // e a conferência mostra o que sobrou
        Assert.Equal(7, report.FailedStepIndex);
    }

    [Fact]
    public async Task Broken_queue_that_cannot_be_read_is_cleared_by_deleting_spool_files()
    {
        // Caso do teste real: fila "bugada", não mostra nem deixa apagar os documentos.
        _fake.Queue.Unreadable = true;
        _fake.QueueFollowsSpoolFolder = true;
        _fake.AddSpoolJob("Samsung M408x Series", 7);
        _fake.AddSpoolJob("ZDesigner TLP 2844", 8);

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Empty(_fake.SpoolFiles());                                   // fila ilegível: limpa tudo
        Assert.Equal(["stop Spooler", "start Spooler"], _fake.Services.Calls);
        Assert.Empty(_fake.Jobs);
    }

    [Fact]
    public async Task Job_still_stuck_after_restart_ends_in_failure_with_spooler_on()
    {
        AddStuckJob();
        _fake.Queue.JobsSurviveCancel = true;

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(7, report.FailedStepIndex);
        Assert.Equal(["stop Spooler", "start Spooler", "stop Spooler", "start Spooler"], _fake.Services.Calls);
        Assert.Equal(ServiceState.Running, _fake.Services.Spooler!.State);
    }

    [Fact]
    public async Task Job_that_only_leaves_after_a_second_restart_is_cleared_like_the_technician_does()
    {
        AddStuckJob();
        _fake.Queue.CancelIgnoredUntilRestarts = 2;

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(["stop Spooler", "start Spooler", "stop Spooler", "start Spooler"], _fake.Services.Calls);
        Assert.Equal([[1, 2, 3, 4, 5]], _elevated.Requests);   // tudo no mesmo pedido de administrador
        Assert.Empty(_fake.Jobs);
    }

    [Fact]
    public async Task Queue_already_empty_after_restart_does_not_restart_again()
    {
        AddStuckJob();

        await RunAsync();

        Assert.Equal(["stop Spooler", "start Spooler"], _fake.Services.Calls);
    }

    [Fact]
    public async Task Jobs_coming_back_after_restart_are_cancelled_again()
    {
        AddStuckJob();
        _fake.Queue.CancelledJobsReturnOnRestart = true;

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(["Samsung M408x Series", "Samsung M408x Series"], _fake.Queue.Cancelled);
        Assert.Empty(_fake.Jobs);
    }

    [Fact]
    public async Task Only_printers_found_stuck_are_touched_by_the_admin_steps()
    {
        AddStuckJob();
        _fake.Jobs.Add(new PrintJobInfo("ZDesigner TLP 2844", PrintJobStatus.Spooling, _fake.Now));
        _fake.AddSpoolJob("Samsung M408x Series", 1);
        _fake.AddSpoolJob("ZDesigner TLP 2844", 2);

        await RunAsync();

        Assert.Equal(["Samsung M408x Series"], _fake.Queue.Cancelled.Distinct());
        Assert.Single(_fake.Jobs, j => j.PrinterName == "ZDesigner TLP 2844");
        Assert.Equal(["00002.SHD", "00002.SPL"], _fake.SpoolFiles());     // arquivos da etiquetadora ficam
    }

    [Fact]
    public void Printing_sequence_is_in_the_catalog_and_every_action_points_to_one()
    {
        Assert.True(SequenceCatalog.TryCreate(PrintingFixSequence.Id, out _));
        var actions = ModuleCatalog.All.SelectMany(m => m.Actions)
            .SelectMany(a => a.Choices ?? [a])
            .ToList();
        foreach (var action in actions)
        {
            Assert.NotNull(action.SequenceId);
            Assert.True(SequenceCatalog.TryCreate(action.SequenceId, out _), action.SequenceId);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("printing.FIX")]
    [InlineData("powershell -c whoami")]
    public void Unknown_sequence_ids_are_rejected(string id) =>
        Assert.False(SequenceCatalog.TryCreate(id, out _));

    /// <summary>Simula o processo administrador: roda o bloco como elevado, no mesmo processo.</summary>
    private sealed class FakeElevatedRunner : IElevatedStepRunner
    {
        public List<int[]> Requests { get; } = [];
        public bool Deny { get; set; }

        public async Task<IReadOnlyList<ProcedureResult>> RunAsync(
            MaintenanceSequence sequence, IReadOnlyList<int> stepIndices, IReadOnlyDictionary<string, string> state,
            IRunEventSink sink, CancellationToken cancellationToken)
        {
            Requests.Add([.. stepIndices]);
            // Como no processo real: só o estado permitido chega, e serializado como argumento.
            var args = new WorkerArguments(sequence.Id, stepIndices, WorkerArguments.NewPipeName(), 1, state);
            Assert.True(WorkerArguments.TryParse(args.ToArgumentList(), out var parsed));
            Assert.True(parsed.StepsAreValidFor(sequence));
            if (!Deny)
                return await new SequenceRunner(isElevated: true)
                    .RunStepsAsync(sequence, stepIndices, sink, cancellationToken, parsed.StateOrEmpty);

            var results = stepIndices.Select((_, k) => k == 0
                ? ProcedureResult.NeedsElevation("negado")
                : ProcedureResult.Skipped("Não executado.")).ToList();
            for (var k = 0; k < stepIndices.Count; k++)
                sink.Publish(new StepFinishedEvent(stepIndices[k], sequence.Steps[stepIndices[k]].Id, results[k]));
            return results;
        }
    }
}
