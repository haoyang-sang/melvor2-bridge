using System.Text.Json;
using System.Text.Json.Serialization;

namespace MelvorBridge.Plans;

/// <summary>
/// Follows the applied plan, one look at the game at a time, and keeps on disk where it is, so that a restarted game
/// goes on with it. Used on the game's main thread only.
/// </summary>
public sealed class PlanRunner
{
    /// <summary>How a step of the current round ended: "done" or "skipped", and why.</summary>
    sealed record StepNote(int Number, string State, string Note);

    /// <summary>Where the plan is.</summary>
    sealed class Progress
    {
        public string State { get; set; } = "running";   // running, paused or finished
        public string? Why { get; set; }
        public int Step { get; set; }                     // index of the current step
        public int Round { get; set; } = 1;
        public double StepMs { get; set; }                // time counted for the current step
        public double RoundMs { get; set; }               // time counted for the steps of this round before it
        public bool Started { get; set; }                 // the plan has started the current step's action
        public string? Ending { get; set; }               // why the current step is over, while its action is still being stopped
        public bool EndSkipped { get; set; }              // ...and whether that counts as skipped
        public DateTime Seen { get; set; }                // the moment StepMs is counted up to
        public bool ByHand { get; set; }                  // paused because somebody asked for it: upkeep rests too
        public bool InFlight { get; set; }                // a one-off command was begun and is not known to have ended
        public List<StepNote> Notes { get; set; } = [];
        [JsonIgnore] public int Idle;                     // looks in a row with nothing running
        [JsonIgnore] public bool Moved;                   // the game's Auto Slayer moved the fight while the step was ending
        [JsonIgnore] public DateTime? BusySince;          // since when the game refuses to stop or start
    }

    /// <summary>What is kept in the state file. Plan is the plan as the client sent it.</summary>
    sealed class Saved
    {
        public int Version { get; set; } = 1;
        public string File { get; set; } = "";
        public DateTime AppliedAt { get; set; }
        public string Source { get; set; } = "";
        public JsonElement Plan { get; set; }
        public Progress At { get; set; } = new();
    }

    /// <summary>Looks in a row with nothing running before that counts as stopped.</summary>
    const int IdleLooks = 3;
    static readonly TimeSpan BusyLimit = TimeSpan.FromMinutes(5), SaveEvery = TimeSpan.FromSeconds(30);
    /// <summary>
    /// Looks this far apart mean the game was away: closed, asleep, on its menu or with another character. The game
    /// then makes up for the missed time itself, with the action that was running, and the plan must not get in
    /// before that: stopping the action first would throw the missed time away. So it does nothing for a moment.
    /// </summary>
    static readonly TimeSpan AwayGap = TimeSpan.FromSeconds(5), CatchUp = TimeSpan.FromSeconds(10);
    static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly PlanStore _store;
    readonly Func<DateTime> _utcNow;
    readonly Action<string> _log;
    Plan? _plan;
    JsonElement _root;
    Progress _at = new();
    string _source = "", _file = "";
    DateTime _applied, _savedAt;
    object? _savedShape;
    bool _safetySet;   // the plan's safety setting has been given to the game since it was applied or resumed
    (string Character, DateTime At)? _looked;   // the last look at the game
    DateTime _caughtUp;                         // nothing is done before this moment
    string? _lastError;

    /// <summary>How often farms and animals are looked at, and how long after the game refused something or raised an error.</summary>
    static readonly TimeSpan TendEvery = TimeSpan.FromSeconds(5), TendAgain = TimeSpan.FromMinutes(5);
    DateTime _tendAt;                           // the next look at farms and animals
    List<string> _needs = [];                   // what upkeep could not do, and why
    (DateTime At, string What)? _tended;        // what upkeep did last

    public PlanRunner(PlanStore store, Func<DateTime> utcNow, Action<string> log)
    {
        (_store, _utcNow, _log) = (store, utcNow, log);
        Load();
    }

    // ---- following the plan ----

    /// <summary>
    /// One look at the game: start, end or leave alone the current step. Call a few times a second. Never throws:
    /// an error in the game's own code pauses the plan, so that it is seen and does not come back at every look.
    /// </summary>
    public void Tick(IPlanGame? game)
    {
        try { Look(game); }
        catch (Exception e)
        {
            if (e.Message != _lastError) _log($"Plan: {e}");
            _lastError = e.Message;
            if (_plan == null || _at.State != "running") return;
            DateTime now = _utcNow();
            Pause(now, $"Something went wrong in the game while following the plan: {e.Message}");
            Settle(now);
        }
    }

    void Look(IPlanGame? game)
    {
        DateTime now = _utcNow();
        if (game == null)
        {
            _looked = null;
            return;
        }
        if (_looked is not { } last || last.Character != game.Character || (now - last.At).Duration() >= AwayGap) _caughtUp = now + CatchUp;
        _looked = (game.Character, now);
        if (_plan == null || game.Character != _plan.Character) return;
        if (_plan.Upkeep != null && !_at.ByHand && now >= _caughtUp && (now >= _tendAt || _tendAt - now > TendAgain)) Tend(_plan.Upkeep, game, now);
        if (_at.State == "finished") return;
        // The game forgets its low-health protection when it closes, and a dangerous action goes on after that. So the
        // plan's setting is given back at the first look, paused or not, before anything else and without waiting.
        if (!_safetySet && _plan.MinHealth is { } minHealth) game.SetSafety(minHealth);
        _safetySet = true;
        if (_at.State != "running" || now < _caughtUp) return;
        if (_plan.Steps[_at.Step] is DoStep doing) Do(doing, game, now);
        else Run((RunStep)_plan.Steps[_at.Step], game, now);
        Settle(now);
    }

    /// <summary>Looks after farms and animals. Whatever goes wrong here is told, and never stops the steps.</summary>
    void Tend(Upkeep upkeep, IPlanGame game, DateTime now)
    {
        Caretaker.Report report;
        try { report = Caretaker.Tend(upkeep, game); }
        catch (Exception e)
        {
            _log($"Upkeep: {e}");
            report = new([], [$"Something went wrong in the game: {e.Message}"], Refused: true);
        }
        _tendAt = now + (report.Refused ? TendAgain : TendEvery);
        if (report.Done.Count > 0)
        {
            _tended = (now, string.Join("; ", report.Done));
            Record(now, "upkeep", null, _tended.Value.What);
        }
        if (report.Needs.Count > 0 && !report.Needs.SequenceEqual(_needs)) Record(now, "upkeep needs", null, string.Join("; ", report.Needs));
        _needs = report.Needs;
    }

    void Do(DoStep step, IPlanGame game, DateTime now)
    {
        if (_at.Ending != null)
        {
            End(step, game, now, _at.Ending, _at.EndSkipped);
            return;
        }
        if (!_at.Started)
        {
            if (PlanCheck.Reached(step, game) is { } already)
            {
                End(step, game, now, $"{already} was reached already");
                return;
            }
            Outcome start = game.Start(step.Action);
            if (start.Kind == OutcomeKind.Done)
            {
                if (_at.StepMs <= 0) Record(now, "started", step);
                (_at.Started, _at.Seen, _at.Idle, _at.BusySince) = (true, now, 0, null);
                // What happened before this step began is not held against it.
                game.TakeDeath();
                game.TakeSafetyStop();
                game.TakeSlayerSwitch();
            }
            else if (start.Kind == OutcomeKind.Busy)
            {
                if (Waited(now)) Pause(now, $"{step.Name} could not start for five minutes: {start.Note}.");
            }
            else if (step.PauseIfFails) Pause(now, $"{step.Name} could not start: {start.Note}.");
            else Leave(now, step, "skipped", $"could not start: {start.Note}");
            return;
        }

        bool running = game.IsRunning(step.Action);
        if (running && game.Held != null)
        {
            // The game holds the action still, as with a paused fight: nothing happens, so no time counts and nothing ends.
            (_at.Seen, _at.Idle) = (now, 0);
            return;
        }
        // Time away from the game counts too, as far as the game itself makes up for it.
        double passed = (now - _at.Seen).TotalMilliseconds;
        if (passed > 0) _at.StepMs += Math.Min(passed, game.MaxAwayMs);
        _at.Seen = now;

        if (running)
        {
            _at.Idle = 0;
            game.TakeSlayerSwitch();   // it led to the step's own enemy again: a click after this is a click
            if (PlanCheck.Reached(step, game) is { } goal) End(step, game, now, $"reached {goal}");
            else if (_at.StepMs >= step.ForMs) End(step, game, now, "time was up");
        }
        else if (game.RunningName is { } other)
        {
            if (game.TakeSlayerSwitch())
            {
                // The game did this and not the player. The next look starts the step's action again.
                Record(now, "taken back", step, $"Auto Slayer had moved the fight to {other}");
                _at.Started = false;
            }
            else Pause(now, $"{other} was started outside the plan.");
        }
        else if (++_at.Idle < IdleLooks) { }   // a moment between two runs of an action is not a stop
        else if (game.TakeDeath() is { } lost) Pause(now, lost.Length > 0 ? $"The character died and lost {lost}." : "The character died.");
        else if (game.TakeSafetyStop() is { } stop) Pause(now, $"Safety stopped the action: {stop}.");
        else if (PlanCheck.Reached(step, game) is { } reached) End(step, game, now, $"reached {reached}");
        else if (_at.StepMs >= step.ForMs) End(step, game, now, "time was up");
        else if (game.Find(step.Action)?.Missing is { } material) End(step, game, now, $"ran out of {material}");
        else if (game.BankFull) Pause(now, "The bank is full.");
        else Pause(now, $"{step.Name} was stopped outside the plan.");
    }

    void Run(RunStep step, IPlanGame game, DateTime now)
    {
        // Noted before the command and not after: if the game dies in between, the plan must not run it a second time.
        // The note stays while the game is too busy for the command, so that waiting does not write a file at every look.
        if (!_at.InFlight)
        {
            _at.InFlight = true;
            Save(now);
        }
        Outcome outcome = game.Run(step.Command, step.With);
        if (outcome.Kind == OutcomeKind.Done) Leave(now, step, "done", "ran");
        else if (outcome.Kind == OutcomeKind.Busy)
        {
            if (Waited(now)) Pause(now, $"{step.Name} could not run for five minutes: {outcome.Note}.");
        }
        else if (step.PauseIfFails) Pause(now, $"{step.Name} failed: {outcome.Note}.");
        else Leave(now, step, "skipped", $"failed: {outcome.Note}");
    }

    /// <summary>True once the game has refused the same thing for too long.</summary>
    bool Waited(DateTime now)
    {
        _at.BusySince ??= now;
        return now - _at.BusySince >= BusyLimit;
    }

    /// <summary>Stops the step's action and moves on. When the game will not stop yet, this is tried again at the next look.</summary>
    void End(DoStep step, IPlanGame game, DateTime now, string why, bool skipped = false)
    {
        (_at.Ending, _at.EndSkipped) = (why, skipped);
        if (game.IsRunning(step.Action) || (_at.Started && game.RunningName != null && (_at.Moved |= game.TakeSlayerSwitch())))
        {
            if (!game.TryStop())
            {
                if (Waited(now)) Pause(now, $"{step.Name} is over ({why}), but the game would not stop it for five minutes.");
                return;
            }
        }
        else if (_at.Started && game.RunningName is { } other)
        {
            // Started by hand while this step was waiting to stop: the next step must not take its place.
            Pause(now, $"{other} was started outside the plan.");
            return;
        }
        Leave(now, step, skipped ? "skipped" : "done", $"{why} after {PlanText.Duration(_at.StepMs)}");
    }

    /// <summary>Notes how the current step ended and moves to the next one, the next round, or the end of the plan.</summary>
    void Leave(DateTime now, Step step, string state, string note)
    {
        _at.Notes.Add(new(step.Number, state, note));
        Record(now, state, step, note);
        _at.RoundMs += _at.StepMs;
        _at.Step++;
        (_at.StepMs, _at.Started, _at.Ending, _at.EndSkipped, _at.InFlight, _at.Idle, _at.BusySince, _at.Moved) = (0, false, null, false, false, 0, null, false);
        if (_at.Step < _plan!.Steps.Count) return;
        if (_plan.Repeat != 0 && _at.Round >= _plan.Repeat) Finish(now, null);
        // Without this a plan whose steps all end at once would go round and round several times a second.
        else if (_at.RoundMs <= 0) Finish(now, "Nothing is left to do: a whole round took no time.");
        else
        {
            _at.Round++;
            (_at.Step, _at.RoundMs) = (0, 0);
            _at.Notes.Clear();
            Record(now, "round", null, $"round {_at.Round}");
        }
    }

    void Finish(DateTime now, string? why)
    {
        (_at.State, _at.Why) = ("finished", why);
        Record(now, "finished", null, why);
        _log("Plan finished." + (why == null ? "" : " " + why));
    }

    void Pause(DateTime now, string why)
    {
        (_at.State, _at.Why, _at.InFlight) = ("paused", why, false);
        Record(now, "paused", _at.Step < _plan!.Steps.Count ? _plan.Steps[_at.Step] : null, why);
        _log("Plan paused: " + why);
    }

    // ---- files ----

    void Record(DateTime now, string what, Step? step = null, string? note = null) =>
        Guarded(() => _store.Append(new { time = now, @event = what, step = step?.Number, name = step?.Name, note }));

    /// <summary>A disk that cannot be written must not stop the plan, let alone the game.</summary>
    void Guarded(Action write)
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log("Plan files: " + e.Message); }
    }

    /// <summary>What a save must not miss. Time counted is saved every half minute instead.</summary>
    object Shape() => (_plan == null ? null : _at.State, _at.Why, _at.Step, _at.Round, _at.Started, _at.Ending, _at.EndSkipped, _at.Notes.Count, (_at.InFlight, _at.ByHand));

    void Save(DateTime now)
    {
        (_savedAt, _savedShape) = (now, Shape());
        Guarded(() =>
        {
            if (_plan == null) _store.Forget();
            else _store.Save(JsonSerializer.Serialize(new Saved { File = _file, AppliedAt = _applied, Source = _source, Plan = _root, At = _at }, s_json));
        });
    }

    /// <summary>Saves when something happened, and now and then while a step is running.</summary>
    void Settle(DateTime now)
    {
        if (!Shape().Equals(_savedShape) || (_plan != null && _at.State == "running" && (now - _savedAt >= SaveEvery || now < _savedAt))) Save(now);
    }

    /// <summary>Takes up the saved plan. A file that cannot be used is set aside: it must never keep the mod from loading.</summary>
    void Load()
    {
        try
        {
            if (_store.Load() is not { } text) return;
            try
            {
                Saved saved = JsonSerializer.Deserialize<Saved>(text, s_json) ?? throw new JsonException("it is empty");
                if (saved.Version != 1) throw new JsonException($"it was written by another version of the mod (format {saved.Version})");
                var problems = new List<Problem>();
                Plan plan = PlanParser.Parse(saved.Plan, problems);
                if (problems.Count > 0) throw new JsonException($"{problems[0].Place}: {problems[0].Text}");
                if (saved.At is not { } at || at.State is not ("running" or "paused" or "finished") || at.Step < 0 || at.Step > plan.Steps.Count
                    || (at.Step == plan.Steps.Count) != (at.State == "finished")) throw new JsonException("it does not say where the plan is");
                at.Notes ??= [];
                (_plan, _root, _at, _source, _file, _applied) = (plan, saved.Plan, at, saved.Source ?? "", saved.File ?? "", saved.AppliedAt);
            }
            catch (Exception e) when (e is not (IOException or UnauthorizedAccessException))
            {
                _log($"The saved plan cannot be used ({e.Message}). It was moved to {_store.SetAside()}.");
                return;
            }
            DateTime now = _utcNow();
            (_savedAt, _savedShape) = (now, Shape());
            if (!_at.InFlight) return;
            Pause(now, $"The game closed while '{_plan.Steps[_at.Step].Name}' was running. Check whether it happened, then skip it, or resume to run it again.");
            Save(now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log("Plan files: " + e.Message); }
    }

    // ---- commands ----

    static CommandException Invalid(List<Problem> problems) => new("invalid_plan",
        $"The plan has {problems.Count} problem{(problems.Count == 1 ? "" : "s")}:\n" + string.Join("\n", problems.Select(p => $"- {p.Place}: {p.Text}")));

    /// <summary>Reads a plan and checks it against the game. Throws invalid_plan with everything that is wrong.</summary>
    static Plan Read(JsonElement root, IPlanGame game, List<(int Step, string Text)> warnings)
    {
        var problems = new List<Problem>();
        Plan plan = PlanParser.Parse(root, problems);
        PlanCheck.AgainstGame(plan, game, problems, warnings);
        return problems.Count == 0 ? plan : throw Invalid(problems);
    }

    static object Warnings(List<(int Step, string Text)> warnings) => warnings.Select(w => new { step = w.Step, text = w.Text }).ToList();

    public object Check(JsonElement root, IPlanGame game)
    {
        var warnings = new List<(int, string)>();
        Plan plan = Read(root, game, warnings);
        double round = plan.Steps.OfType<DoStep>().Sum(d => d.ForMs) / 1000;
        return new
        {
            ok = true,
            steps = plan.Steps.Select(s => new { number = s.Number, name = s.Name, what = PlanText.Describe(s), seconds = s is DoStep d ? d.ForMs / 1000 : (double?)null }).ToList(),
            longestSeconds = plan.Repeat == 0 ? (double?)null : round * plan.Repeat,
            warnings = Warnings(warnings),
        };
    }

    static string What(Step step) => step is DoStep doing ? doing.Action : ((RunStep)step).Command;

    /// <summary>
    /// Makes this the plan to follow. Nothing changes when the plan is refused. When the new plan still has the step
    /// the old one is in (same name, same action or command), it goes on there, with the time the step has had;
    /// otherwise, or with <paramref name="restart"/>, it begins at the top. A paused plan stays paused, for the reason
    /// it had: whoever paused it, by hand or by starting something else in the game, is not overruled by a new file.
    /// </summary>
    public object Apply(JsonElement root, string source, string file, bool restart, bool paused, IPlanGame game)
    {
        root = root.Clone();   // the plan outlives the request it came in
        var warnings = new List<(int, string)>();
        Plan plan = Read(root, game, warnings);
        DateTime now = _utcNow();
        var at = new Progress { Seen = now };
        if (!restart && _plan != null && _at.State != "finished")
        {
            Step was = _plan.Steps[_at.Step];
            int same = plan.Steps.ToList().FindIndex(s => s.GetType() == was.GetType() && s.Name.Equals(was.Name, StringComparison.OrdinalIgnoreCase)
                && What(s).Equals(What(was), StringComparison.OrdinalIgnoreCase));
            if (same >= 0)
            {
                (at.Step, at.StepMs, at.RoundMs) = (same, _at.StepMs, _at.RoundMs);
                at.Round = plan.Repeat == 0 || _at.Round <= plan.Repeat ? _at.Round : 1;
                // A running step is not interrupted, and its clock is not either.
                if (_at.State == "running") (at.Started, at.Seen) = (_at.Started, _at.Seen);
                at.Notes.AddRange(plan.Steps.Take(same).Select(s => new StepNote(s.Number, "skipped", "the plan was applied past this step")));
            }
        }
        if (paused) (at.State, at.Why, at.ByHand) = ("paused", "Applied paused. Resume it to start.", true);
        else if (_plan != null && _at.State == "paused") (at.State, at.Why, at.ByHand) = ("paused", _at.Why, _at.ByHand);
        (_plan, _root, _at, _source, _file, _applied, _safetySet) = (plan, root, at, source, file, now, false);
        (_tendAt, _needs, _tended) = (default, [], null);
        (_looked, _caughtUp) = ((game.Character, now), default);   // whoever applies a plan is looking at a game in play
        Record(now, "applied", null, $"{file}, {plan.Steps.Count} step{(plan.Steps.Count == 1 ? "" : "s")}" + (at.Step > 0 ? $", going on in step {at.Step + 1}" : "")
            + (at.State == "paused" ? ", paused" : ""));
        Guarded(() => _store.Keep(source, now));
        Save(now);
        _log($"Plan applied: {file}");
        var status = Status(game);
        status["warnings"] = Warnings(warnings);
        if (at.State == "paused") status["hint"] = "The plan is paused, so nothing was started. Use plan resume to go on.";
        return status;
    }

    /// <summary>The plan that can still be steered, or a refusal.</summary>
    Plan Steerable() => _plan == null ? throw new CommandException("refused", "There is no plan.")
        : _at.State == "finished" ? throw new CommandException("refused", "The plan is finished. Apply it again to run it again.") : _plan;

    /// <summary>Stops following the plan. The game is left as it is and the step's time stops counting.</summary>
    public void PauseByHand(string why)
    {
        Steerable();
        if (_at.State != "running")
        {
            // Paused already, by itself: now upkeep rests too.
            _at.ByHand = true;
            Settle(_utcNow());
            return;
        }
        Pause(_utcNow(), why);
        _at.ByHand = true;
        Settle(_utcNow());
    }

    /// <summary>Goes on with the current step: its action is started again and keeps the time it had left.</summary>
    public void Resume()
    {
        Steerable();
        if (_at.State != "paused") return;
        DateTime now = _utcNow();
        (_at.ByHand, _tendAt) = (false, default);
        (_at.State, _at.Why, _at.Started, _at.Ending, _at.EndSkipped, _at.Idle, _at.BusySince, _at.Moved, _at.Seen) = ("running", null, false, null, false, 0, null, false, now);
        _safetySet = false;
        Record(now, "resumed", _plan!.Steps[_at.Step]);
        Settle(now);
    }

    /// <summary>Ends the current step now. A paused plan only moves on; it does not touch the game.</summary>
    public void Skip(IPlanGame? game)
    {
        Step step = Steerable().Steps[_at.Step];
        DateTime now = _utcNow();
        if (_at.State == "running" && game?.Character == _plan!.Character && step is DoStep doing) End(doing, game, now, "skipped by hand", skipped: true);
        else Leave(now, step, "skipped", "skipped by hand");
        Settle(now);
    }

    /// <summary>The status without the list of steps, for the game's general status.</summary>
    public Dictionary<string, object?> Brief(IPlanGame? game)
    {
        var status = Status(game);
        status.Remove("steps");
        return status;
    }

    /// <summary>Forgets the plan. The game is left as it is.</summary>
    public void Clear()
    {
        if (_plan == null) return;
        DateTime now = _utcNow();
        (_plan, _at) = (null, new Progress());
        Record(now, "cleared");
        Save(now);
    }

    /// <summary>The file that was applied, as it was written.</summary>
    public object Show() => _plan == null ? throw new CommandException("refused", "There is no plan.")
        : new { file = _file, appliedAt = _applied, source = _source };

    public object Log(int limit) => _store.Tail(Math.Clamp(limit, 1, 500));

    public Dictionary<string, object?> Status(IPlanGame? game)
    {
        if (_plan is not { } plan) return new() { ["state"] = "none" };
        bool finished = _at.State == "finished";
        Step? current = finished ? null : plan.Steps[_at.Step];
        double left = plan.Steps.Skip(_at.Step + 1).OfType<DoStep>().Sum(d => d.ForMs) + (current is DoStep doing ? Math.Max(0, doing.ForMs - _at.StepMs) : 0);
        // A running plan only runs for its own character.
        (string state, string? why) = _at.State != "running" ? (_at.State, _at.Why)
            : game?.Character != plan.Character ? ("waiting", (game == null ? "No character is open." : $"'{game.Character}' is open.") + $" The plan goes on when '{plan.Character}' is.")
            : _utcNow() < _caughtUp ? ("running", "The game was away. The plan goes on in a moment, once the game has caught up.")
            : _at.Started && game is { Held: { } held } ? ("running", $"{held}. The plan goes on when the game does.") : ("running", null);
        return new()
        {
            ["state"] = state,
            ["why"] = why,
            ["file"] = _file,
            ["appliedAt"] = _applied,
            ["character"] = plan.Character,
            ["goal"] = plan.Goal,
            ["round"] = _at.Round,
            ["repeat"] = plan.Repeat == 0 ? "forever" : plan.Repeat,
            ["step"] = current == null ? null : new
            {
                number = current.Number, of = plan.Steps.Count, name = current.Name, what = PlanText.Describe(current),
                spentSeconds = Math.Floor(_at.StepMs / 1000),
                forSeconds = current is DoStep d ? d.ForMs / 1000 : (double?)null,
                leftSeconds = current is DoStep d2 ? Math.Ceiling(Math.Max(0, d2.ForMs - _at.StepMs) / 1000) : (double?)null,
                until = (current as DoStep)?.Until.Select(g => new
                {
                    goal = g.ToString(), now = game == null ? null : g.Now(game), want = g.Amount,
                }).ToList(),
            },
            ["steps"] = plan.Steps.Select((s, i) =>
            {
                StepNote? note = _at.Notes.LastOrDefault(n => n.Number == s.Number);
                return new
                {
                    number = s.Number, name = s.Name, what = PlanText.Describe(s),
                    state = note?.State ?? (!finished && i == _at.Step ? "current" : i < _at.Step ? "done" : "waiting"), note = note?.Note,
                };
            }).ToList(),
            ["leftSeconds"] = Math.Ceiling(left / 1000),
            ["upkeep"] = plan.Upkeep == null ? null : new
            {
                state = _at.ByHand ? "paused" : state == "waiting" ? "waiting" : "running",
                looksAfter = new[] { plan.Upkeep.Farm == null ? null : "farm", plan.Upkeep.Ranch == null ? null : "ranch", plan.Upkeep.Upgrades == null ? null : "upgrades" }.OfType<string>().ToList(),
                last = _tended is { } tended ? new { time = tended.At, what = tended.What } : null,
                needs = _needs,
                compost = Caretaker.Compost(plan.Upkeep, game),
                upgrades = Caretaker.Upgrades(plan.Upkeep, game),
            },
        };
    }
}
