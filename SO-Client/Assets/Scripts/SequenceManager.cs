using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Owns sequence execution, tutorial curriculum progression, and completion UI.
/// Game scene: configured via <see cref="MatchSettings"/>; menu passes scenario id only.
/// </summary>
[DefaultExecutionOrder(-200)]
public class SequenceManager : MonoBehaviour
{
    [Header("Manager References")]
    public GameMaster gameMaster;
    public MasterGrid masterGrid;
    public CameraManager cameraManager;
    public GameObject sequenceGlobalCanvas;
    public TMP_Text sequenceDialogText;

    [Header("Sequence dialog controls (inspector)")]
    [Tooltip("Full-screen invisible tap catcher on SequenceGlobalCanvas. Leave disabled in the scene; enabled while dialogue waits for continue. Wire its Button On Click to NotifyDialogAdvanceFromSequenceDialogPanelTap.")]
    public GameObject dialogFullscreenTapBlocker;
    [Tooltip("Optional. Wire its Button On Click to SkipDialogSequence. Hidden during tutorial matches; shown for other sequences.")]
    public Button skipDialogButton;

    public GameObject sequenceCharacterPortrait;
    [Tooltip("Animator on the portrait. Needs a Bool parameter named SequenceCharacterPortraitAnimate; true while dialogue is typing.")]
    public Animator sequenceCharacterPortraitAnimator;
    private static readonly int sequenceCharacterPortraitAnimateTalk = Animator.StringToHash("SequenceCharacterPortraitAnimateTalk");

    [Header("Dialogue typing")]
    [Tooltip("Reveal dialogue one character at a time before waiting for continue.")]
    public bool enableDialogueTyping = true;
    [Tooltip("Seconds between ordinary character reveals.")]
    public float dialogueTypingSpeed = 0.03f;
    [Tooltip("Extra pause after sentence punctuation and single line breaks.")]
    public float dialoguePauseSpeed = 0.35f;

    [Header("Sequence Sources (Resources Paths)")]
    public bool runIntroOnStart = true;
    public string introSequenceResourcePath;
    public string outroSequenceResourcePath;

    [Header("Game scene — dev play mode")]
    [Tooltip("When on, pressing Play in Game scene applies a tutorial scenario before map load. When off, GameMaster loads the skirmish/default map from MatchSettings (menu) or GameMaster export fields.")]
    public bool playTestTutorialOnStart = true;
    [Tooltip("When on, starts at Play Test Scenario Id instead of the first curriculum lesson.")]
    public bool useCustomPlayTestScenario;
    [Tooltip("scenarioId from tutorial_curriculum_manifest.json (tracks or extraScenarios).")]
    public string playTestScenarioId = "tutorial_universal_intro";
    [Tooltip("Optional Resources path without .json — overrides the manifest sequence for Play Test Scenario Id.")]
    public string playTestSequenceResourcePathOverride = "";

    [Header("Tutorial — full curriculum playtest")]
    [Tooltip("After each lesson completes, auto-load the next lesson without the completion panel. Leave off for player builds so Return to Menu / Next Tutorial is shown.")]
    public bool autoRunFullCurriculum = false;
    [Tooltip("Seconds after lesson complete before loading next (0 = next frame).")]
    public float autoAdvanceDelaySeconds = 0.35f;

    [Header("Tutorial — UI key bindings (Inspector)")]
    [Tooltip("Maps sequence JSON uiTarget keys to scene UI objects and Selectables.")]
    [SerializeField]
    private List<UiBindingEntry> uiBindings = new List<UiBindingEntry>();

    [Header("Tutorial — guideClick UI gate (Inspector)")]
    [Tooltip("UIMaster/PriorityUIElements — stays clickable during guideClick waits.")]
    public Transform priorityUiRoot;
    [Tooltip("Typically UIMaster — all other Selectables here are disabled except the guide target.")]
    public Transform uiGateScanRoot;

    [Header("Tutorial — completion UI (Inspector)")]
    [Tooltip("Button row under DialogContainer (bottom of the sequence dialog). Inactive by default. Wire Next Tutorial → OnNextLessonClicked, Return to Menu → OnBackToTutorialsClicked, Replay Tutorial → OnReplayTutorialClicked.")]
    public GameObject completionPanel;
    public Button nextLessonButton;
    public Button backToTutorialsButton;
    public Button replayTutorialButton;
    [Tooltip("Obsolete — completion copy now uses sequenceDialogText. Safe to leave unassigned.")]
    public TMP_Text completionTitleText;

    bool completionPanelVisible;

    private readonly Dictionary<string, BaseUnit> unitRefs = new Dictionary<string, BaseUnit>();
    private readonly Dictionary<string, BaseStructure> structureRefs = new Dictionary<string, BaseStructure>();
    private readonly HashSet<string> highlightedUiTargets = new HashSet<string>();
    private readonly Dictionary<string, Coroutine> uiHighlightCoroutines = new Dictionary<string, Coroutine>();
    private readonly Dictionary<string, List<UiHighlightFlashTarget>> uiHighlightTargets =
        new Dictionary<string, List<UiHighlightFlashTarget>>();
    private readonly HashSet<BaseUnit> highlightedUnits = new HashSet<BaseUnit>();
    private readonly HashSet<BaseStructure> highlightedStructures = new HashSet<BaseStructure>();
    private readonly HashSet<MovementSquare> highlightedMovementSquares = new HashSet<MovementSquare>();
    private Vector2Int? highlightedTilePos;
    private bool isRunningSequence;
    private bool inputLocked;
    private bool waitingForGameplayClick;
    private bool gameplayClickSatisfied;
    private GameplayClickExpectation expectedGameplayClick;
    private TargetDto pendingGuideHighlightTarget;
    private int pendingGuideHighlightStepIndex = -1;
    private bool guideClickHintHighlightActive;
    private bool guidedClickGateActive;
    private bool waitingForProductionClick;
    private string expectedProductionUnitType;
    private bool initialSequenceLoadMapStepConsumed;

    struct SavedSelectableState
    {
        public Selectable selectable;
        public bool interactable;
    }

    readonly List<SavedSelectableState> gatedSelectableStates = new List<SavedSelectableState>();

    private Graphic dialogArrowGraphicOptional;
    private bool dialogUiInfrastructureReady;
    private bool savedTmpRaycast;
    private bool savedPortraitRaycast;
    private bool dialogArrowStoredRaycast;
    private Action dialogAdvanceSignalRaise;

    /// <summary>When true: block camera/world taps and non-sequence HUD; only sequence dialog taps and Skip proceed.</summary>
    private bool waitingForDialogContinue;
    /// <summary>Player chose Skip dialog — exits the remainder of the current sequence cleanly.</summary>
    private bool sequenceSkippedRequested;

    enum LessonDialogTapGuard
    {
        Off,
        WaitForPointerRelease,
        WaitForNewPress,
        Pressed
    }

    /// <summary>
    /// Next Tutorial / Replay click is delivered again when the next lesson turns on the full-screen
    /// tap catcher. Ignore that click until the pointer has fully released and the player presses again.
    /// </summary>
    LessonDialogTapGuard lessonDialogTapGuard;

    /// <remarks>Dialogue continue blocks all input; guided clicks allow world pickers through CameraManager.</remarks>
    public bool SuppressNonDialogueGameplayInput()
    {
        if (waitingForDialogContinue)
        {
            return true;
        }

        if (waitingForGameplayClick)
        {
            return false;
        }

        return inputLocked;
    }

    private sealed class GameplayClickExpectation
    {
        public BaseUnit unit;
        public BaseStructure structure;
        public ClickableObject clickable;
    }

    public bool IsInputLocked()
    {
        return inputLocked;
    }

    public bool IsSequenceRunning()
    {
        return isRunningSequence;
    }

    void Awake()
    {
        if (gameMaster != null)
        {
            gameMaster.HideChoicePanel();
        }

        if (completionPanel != null)
        {
            completionPanel.SetActive(false);
            completionPanelVisible = false;
        }

        PrepareDialogInfrastructure();
        BootstrapMatchSettingsIfNeeded();
        RefreshSkipDialogButton();
    }

    void Update()
    {
        if (lessonDialogTapGuard == LessonDialogTapGuard.Off)
        {
            return;
        }

        // Runs before EventSystem (script order -200), so a real press is visible before its On Click.
        if (lessonDialogTapGuard == LessonDialogTapGuard.WaitForPointerRelease)
        {
            if (!PrimaryPointerBusyThisFrame())
            {
                lessonDialogTapGuard = LessonDialogTapGuard.WaitForNewPress;
            }

            return;
        }

        if (lessonDialogTapGuard == LessonDialogTapGuard.WaitForNewPress
            && waitingForDialogContinue
            && PrimaryPointerPressedThisFrame())
        {
            lessonDialogTapGuard = LessonDialogTapGuard.Pressed;
        }
    }

    /// <summary>Runs an optional leading loadMap step before gameplay / StartTurn.</summary>
    public IEnumerator EnsureSequenceMapReady(string resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
        {
            yield break;
        }

        TextAsset textAsset = Resources.Load<TextAsset>(resourcePath);
        if (textAsset == null)
        {
            yield break;
        }

        if (!SequenceParser.TryParse(textAsset.text, out SequenceFileDto sequence, out string parseError))
        {
            Debug.LogWarning($"[SequenceManager] EnsureSequenceMapReady: could not parse '{resourcePath}': {parseError}");
            yield break;
        }

        if (sequence.steps == null || sequence.steps.Count == 0)
        {
            yield break;
        }

        SequenceStepDto firstStep = sequence.steps[0];
        if (firstStep == null
            || !string.Equals(firstStep.type?.Trim(), "loadMap", StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        yield return ExecuteLoadMap(0, firstStep);
        initialSequenceLoadMapStepConsumed = true;
    }

    /// <summary>Call from GameMaster.Start after map load — runs intro sequence from MatchSettings.</summary>
    public void BeginFromMatchSettings()
    {
        if (MatchSettings.gameMode != MatchSettings.MatchGameMode.Tutorial)
        {
            return;
        }

        RebuildMapPieceRefs();
        EnsureSequenceDialogOpen();

        string path = MatchSettings.GetIntroSequenceResourcePath();
        if (string.IsNullOrWhiteSpace(path))
        {
            Debug.LogWarning("[SequenceManager] Tutorial mode but no intro sequence path.");
            return;
        }

        introSequenceResourcePath = path;
        runIntroOnStart = true;
        TryRunIntroSequence();
    }

    void BootstrapMatchSettingsIfNeeded()
    {
        if (!playTestTutorialOnStart || MatchSettings.isInit)
        {
            return;
        }

        string scenarioId = useCustomPlayTestScenario
            ? playTestScenarioId?.Trim()
            : SequenceCurriculum.GetFirstPlayableScenarioId();
        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            Debug.LogError("[SequenceManager] playTestTutorialOnStart: no scenario id to apply.");
            return;
        }

        string sequenceOverride = string.IsNullOrWhiteSpace(playTestSequenceResourcePathOverride)
            ? null
            : playTestSequenceResourcePathOverride.Trim();
        if (!MatchSettings.ApplyScenarioPayload(scenarioId, sequenceOverride))
        {
            Debug.LogError($"[SequenceManager] playTestTutorialOnStart: could not apply scenario '{scenarioId}'.");
            return;
        }

        Debug.Log($"[SequenceManager] playTestTutorialOnStart: starting at '{scenarioId}'"
            + (sequenceOverride != null ? $" (sequence override: '{sequenceOverride}')" : "") + ".");
    }

    /// <summary>Wire from SequenceDialogFullscreenTapReceiver Button On Click in the Inspector.</summary>
    public void NotifyDialogAdvanceFromSequenceDialogPanelTap()
    {
        TryRaiseDialogFullscreenTapAdvance();
    }

    public bool HasOutroSequence()
    {
        return !string.IsNullOrWhiteSpace(outroSequenceResourcePath);
    }

    public void TryRunIntroSequence()
    {
        if (!runIntroOnStart || string.IsNullOrWhiteSpace(introSequenceResourcePath))
        {
            return;
        }

        StartCoroutine(RunSequenceFromResources(introSequenceResourcePath, null));
    }

    public IEnumerator RunOutroThen(Action onComplete)
    {
        if (string.IsNullOrWhiteSpace(outroSequenceResourcePath))
        {
            onComplete?.Invoke();
            yield break;
        }

        yield return RunSequenceFromResources(outroSequenceResourcePath, onComplete);
    }

    /// <summary>Called from <see cref="BaseUnit.StaticSpriteHasBeenClicked"/> when the player selects a unit.</summary>
    /// <summary>Returns true when gameplay should process the click (unit move, structure select, etc.).</summary>
    public bool TryAcceptGuidedUnitClick(BaseUnit unit)
    {
        if (unit == null)
        {
            return false;
        }

        if (!guidedClickGateActive)
        {
            return true;
        }

        if (waitingForGameplayClick
            && expectedGameplayClick != null
            && expectedGameplayClick.unit != null
            && ReferenceEquals(expectedGameplayClick.unit, unit))
        {
            gameplayClickSatisfied = true;
            return true;
        }

        TryStartGuideClickHintHighlight();
        return false;
    }

    /// <summary>Returns true when gameplay should process the structure click.</summary>
    public bool TryAcceptGuidedStructureClick(BaseStructure structure)
    {
        if (structure == null)
        {
            return false;
        }

        if (!guidedClickGateActive)
        {
            return true;
        }

        if (waitingForGameplayClick
            && expectedGameplayClick != null
            && expectedGameplayClick.structure != null
            && ReferenceEquals(expectedGameplayClick.structure, structure))
        {
            gameplayClickSatisfied = true;
            return true;
        }

        TryStartGuideClickHintHighlight();
        return false;
    }

    /// <summary>Returns true when gameplay should process a production-button click.</summary>
    public bool TryAcceptGuidedProductionClick(BaseUnit unit)
    {
        if (unit == null)
        {
            return false;
        }

        if (!guidedClickGateActive)
        {
            return true;
        }

        if (!waitingForProductionClick)
        {
            TryStartGuideClickHintHighlight();
            return false;
        }

        if (string.IsNullOrWhiteSpace(expectedProductionUnitType)
            || !string.Equals(unit.unitName, expectedProductionUnitType, StringComparison.OrdinalIgnoreCase))
        {
            TryStartGuideClickHintHighlight();
            return false;
        }

        return true;
    }

    /// <summary>Returns true when gameplay should process the clickable (e.g. movement square).</summary>
    public bool TryAcceptGuidedClickableClick(ClickableObject clickable)
    {
        if (clickable == null)
        {
            return false;
        }

        if (!guidedClickGateActive)
        {
            return true;
        }

        if (waitingForGameplayClick
            && expectedGameplayClick != null
            && expectedGameplayClick.clickable != null
            && ReferenceEquals(expectedGameplayClick.clickable, clickable))
        {
            gameplayClickSatisfied = true;
            return true;
        }

        TryStartGuideClickHintHighlight();
        return false;
    }

    /// <summary>World tap with no clickable while guideClick gate is active.</summary>
    public void NotifyWrongGameplayWorldClick()
    {
        if (!guidedClickGateActive)
        {
            return;
        }

        TryStartGuideClickHintHighlight();
    }

    private IEnumerator RunSequenceFromResources(string resourcePath, Action onComplete)
    {
        if (isRunningSequence)
        {
            Debug.LogWarning("[SequenceManager] Sequence already running, ignoring new request.");
            yield break;
        }

        TextAsset textAsset = Resources.Load<TextAsset>(resourcePath);
        if (textAsset == null)
        {
            Debug.LogError($"[SequenceManager] Could not load sequence JSON at Resources path '{resourcePath}'.");
            yield break;
        }

        if (!SequenceParser.TryParse(textAsset.text, out SequenceFileDto sequence, out string parseError))
        {
            Debug.LogError($"[SequenceManager] Failed parsing sequence at '{resourcePath}': {parseError}");
            yield break;
        }

        if (SequenceCurriculum.TryApplySequenceMatchOverrides(sequence))
        {
            if (gameMaster != null)
            {
                gameMaster.SyncFromMatchSettings();
            }
        }

        sequenceSkippedRequested = false;
        isRunningSequence = true;
        EnsureSequenceDialogOpen();
        if (gameMaster != null && MatchSettings.gameMode == MatchSettings.MatchGameMode.Tutorial)
        {
            gameMaster.SetTutorialMatchVictorySuppressed(false);
        }

        Debug.Log($"[SequenceManager] Running sequence '{sequence.sequenceId}' ({sequence.steps.Count} steps).");

        int startStepIndex = 0;
        if (initialSequenceLoadMapStepConsumed
            && sequence.steps.Count > 0
            && sequence.steps[0] != null
            && string.Equals(sequence.steps[0].type?.Trim(), "loadMap", StringComparison.OrdinalIgnoreCase))
        {
            startStepIndex = 1;
            initialSequenceLoadMapStepConsumed = false;
        }

        try
        {
            for (int i = startStepIndex; i < sequence.steps.Count && !sequenceSkippedRequested; i++)
            {
                SequenceStepDto step = sequence.steps[i];
                yield return ExecuteStep(sequence.sequenceId, i, step);
            }
        }
        finally
        {
            TearDownSequencePresentation();
            isRunningSequence = false;
            onComplete?.Invoke();
        }
    }

    private IEnumerator ExecuteStep(string sequenceId, int stepIndex, SequenceStepDto step)
    {
        string stepType = step.type == null ? string.Empty : step.type.Trim();
        Debug.Log($"[SequenceManager] sequence={sequenceId} step={stepIndex} type={stepType}");

        switch (stepType)
        {
            case "dialogue":
                yield return PresentDialogueStep(sequenceId, stepIndex, step);
                break;

            case "cameraFocus":
            {
                if (TryResolveCameraFocusWorldPosition(step.target, out Vector2 focusWorldPos))
                {
                    float moveDuration = step.durationMs > 0 ? step.durationMs / 1000f : 1f;
                    yield return cameraManager.MoveToAndWait(focusWorldPos, moveDuration);
                }
                else
                {
                    LogStepError(stepIndex, "cameraFocus target could not be resolved.");
                }

                break;
            }

            case "cameraMove":
            {
                if (TryResolveCameraFocusWorldPosition(step.target, out Vector2 moveWorldPos)
                    || TryResolveCameraFocusWorldPosition(step.to, out moveWorldPos))
                {
                    float moveDuration = step.durationMs > 0 ? step.durationMs / 1000f : 1f;
                    yield return cameraManager.MoveToAndWait(moveWorldPos, moveDuration);
                }
                else
                {
                    LogStepError(stepIndex, "cameraMove target could not be resolved.");
                }

                break;
            }

            case "spawnUnit":
                ExecuteSpawnUnit(stepIndex, step);
                yield return WaitForDurationMs(step.durationMs);
                break;

            case "moveUnit":
                ExecuteMoveUnit(stepIndex, step);
                yield return WaitForDurationMs(step.durationMs);
                break;

            case "CaptureStructure":
                yield return ExecuteCapture(stepIndex, step);
                break;

            case "setInputLock":
                SetInputLock(step.locked, step.reason);
                break;

            case "setMatchVictory":
                if (gameMaster != null)
                {
                    gameMaster.SetTutorialMatchVictorySuppressed(step.suppressMatchVictory);
                }

                break;

            case "setPlayerResources":
                ExecuteSetPlayerResources(stepIndex, step);
                break;

            case "setPieceFillColor":
                yield return ExecuteSetPieceFillColor(stepIndex, step);
                break;

            case "loadMap":
                yield return ExecuteLoadMap(stepIndex, step);
                break;

            case "wait":
                yield return WaitForDurationMs(step.durationMs);
                break;

            case "requireClick":
                yield return WaitForGameplayClick(stepIndex, step.target, step.timeoutMs);
                break;

            case "setUiInteractable":
                ApplyUiInteractable(stepIndex, step);
                break;

            case "requireUiClick":
                yield return WaitForUiClick(stepIndex, step.uiTarget, step.timeoutMs);
                break;

            case "setFocusMask":
                // Placeholder hook for future UI mask implementation.
                Debug.Log($"[SequenceManager] setFocusMask mode={step.mode}");
                break;

            case "highlightTarget":
                ApplyHighlightForTarget(stepIndex, step.target, true);
                break;

            case "clearHighlights":
                // JsonUtility gives omitted nested objects a non-null empty instance, so check for real content.
                if (step.target != null
                    && (!string.IsNullOrWhiteSpace(step.target.unitId)
                        || !string.IsNullOrWhiteSpace(step.target.structureId)
                        || !string.IsNullOrWhiteSpace(step.target.uiTarget)))
                {
                    ApplyHighlightForTarget(stepIndex, step.target, false);
                }
                else
                {
                    ClearAllHighlights();
                }
                break;

            case "showTutorialHint":
                Debug.Log($"[SequenceManager] showTutorialHint text='{step.text}'");
                break;

            case "hideTutorialHint":
                Debug.Log("[SequenceManager] hideTutorialHint");
                break;

            case "missionHook":
                Debug.Log($"[SequenceManager] missionHook={step.hook}");
                break;

            case "guideClick":
                yield return ExecuteGuideClick(sequenceId, stepIndex, step);
                break;

            case "guideProduce":
                yield return ExecuteGuideProduce(sequenceId, stepIndex, step);
                break;

            case "endPlayerTurn":
                yield return ExecuteEndPlayerTurn(stepIndex, step);
                break;

            case "showTutorialComplete":
                yield return ShowTutorialCompleteAndWait(step);
                break;

            default:
                LogStepError(stepIndex, $"Unsupported step type '{stepType}'.");
                break;
        }
    }

    public void PrepareForTutorialRestart()
    {
        initialSequenceLoadMapStepConsumed = false;
        sequenceSkippedRequested = true;
        StopAllCoroutines();
        ClearAllHighlights();
        unitRefs.Clear();
        structureRefs.Clear();
        waitingForGameplayClick = false;
        expectedGameplayClick = null;
        gameplayClickSatisfied = false;
        pendingGuideHighlightTarget = null;
        pendingGuideHighlightStepIndex = -1;
        guideClickHintHighlightActive = false;
        waitingForProductionClick = false;
        expectedProductionUnitType = null;
        EndGuidedClickGate();
        waitingForDialogContinue = false;
        isRunningSequence = false;
        inputLocked = false;
        if (gameMaster != null)
        {
            gameMaster.CloseOverlayMenus();
            gameMaster.SetTutorialMatchVictorySuppressed(false);
        }
    }

    private IEnumerator ShowTutorialCompleteAndWait(SequenceStepDto step)
    {
        HandleSequenceComplete(step);

        if (autoRunFullCurriculum)
        {
            yield break;
        }

        while (completionPanelVisible)
        {
            yield return null;
        }
    }

    void HandleSequenceComplete(SequenceStepDto step)
    {
        if (!string.IsNullOrWhiteSpace(MatchSettings.scenarioId))
        {
            SequenceCurriculum.MarkCompleted(MatchSettings.scenarioId);
        }

        bool hasNext = SequenceCurriculum.TryGetNextScenarioId(MatchSettings.scenarioId, out string nextId);

        if (autoRunFullCurriculum)
        {
            if (hasNext)
            {
                Debug.Log($"[SequenceManager] autoRunFullCurriculum: advancing to '{nextId}'.");
                StartCoroutine(AutoAdvanceToNextLesson());
            }
            else
            {
                Debug.Log("[SequenceManager] autoRunFullCurriculum: curriculum finished.");
                HideCompletionPanel();
            }

            return;
        }

        if (completionPanel == null)
        {
            Debug.LogWarning("[SequenceManager] completionPanel (dialog button row) not assigned.");
            return;
        }

        EndDialogContinueMode();
        SetDialogArrowVisible(false);
        PresentCompletionDialogText(step, hasNext, nextId);

        if (nextLessonButton != null)
        {
            nextLessonButton.gameObject.SetActive(hasNext);
            nextLessonButton.interactable = hasNext;
        }

        if (backToTutorialsButton != null)
        {
            backToTutorialsButton.gameObject.SetActive(true);
            backToTutorialsButton.interactable = true;
        }

        if (replayTutorialButton != null)
        {
            replayTutorialButton.gameObject.SetActive(true);
            replayTutorialButton.interactable = true;
        }

        if (sequenceGlobalCanvas != null)
        {
            sequenceGlobalCanvas.SetActive(true);
        }

        completionPanel.SetActive(true);
        completionPanelVisible = true;
    }

    void PresentCompletionDialogText(SequenceStepDto step, bool hasNext, string nextScenarioId)
    {
        if (sequenceDialogText == null)
        {
            Debug.LogWarning("[SequenceManager] sequenceDialogText not assigned; cannot show completion copy in dialog.");
            return;
        }

        string body = step != null ? step.text : null;
        if (string.IsNullOrWhiteSpace(body))
        {
            if (hasNext
                && SequenceCurriculum.TryGetTrackForScenario(nextScenarioId, out SequenceCurriculumTrackDto nextTrack)
                && !string.IsNullOrWhiteSpace(nextTrack.title))
            {
                body = $"<b>Lesson complete</b>\n\nUp next: {nextTrack.title.Trim()}";
            }
            else
            {
                body = "<b>Tutorials complete</b>\n\nReturn to the menu when you're ready.";
            }
        }

        EnsureDialogTextPaged();
        sequenceDialogText.text = body;
        sequenceDialogText.pageToDisplay = 1;
        sequenceDialogText.maxVisibleCharacters = int.MaxValue;
        sequenceDialogText.ForceMeshUpdate();
    }

    IEnumerator AutoAdvanceToNextLesson()
    {
        HideCompletionPanel();

        if (autoAdvanceDelaySeconds > 0f)
        {
            yield return new WaitForSeconds(autoAdvanceDelaySeconds);
        }
        else
        {
            yield return null;
        }

        OnNextLessonClicked();
    }

    public void HideCompletionPanel()
    {
        completionPanelVisible = false;
        if (completionPanel != null)
        {
            completionPanel.SetActive(false);
        }

        SetDialogArrowVisible(true);
    }

    void SetDialogArrowVisible(bool visible)
    {
        if (sequenceGlobalCanvas == null)
        {
            return;
        }

        Transform dialogArrow = sequenceGlobalCanvas.transform.Find("Dialog Arrow");
        if (dialogArrow != null)
        {
            dialogArrow.gameObject.SetActive(visible);
        }
    }

    /// <summary>Wire Next Tutorial button On Click in Inspector.</summary>
    public void OnNextLessonClicked()
    {
        if (!SequenceCurriculum.TryGetNextScenarioId(MatchSettings.scenarioId, out string nextScenarioId))
        {
            return;
        }

        lessonDialogTapGuard = LessonDialogTapGuard.WaitForPointerRelease;
        HideCompletionPanel();
        if (gameMaster != null)
        {
            gameMaster.StartCoroutine(gameMaster.RestartTutorialScenario(nextScenarioId));
        }
    }

    /// <summary>Wire Return to Menu button On Click in Inspector.</summary>
    public void OnBackToTutorialsClicked()
    {
        HideCompletionPanel();
        MatchSettings.openTutorialMenuOnLoad = true;
        if (gameMaster != null)
        {
            gameMaster.LoadMainMenuScreen();
        }
    }

    /// <summary>Wire Replay Tutorial button On Click in Inspector. Restarts the lesson that just finished.</summary>
    public void OnReplayTutorialClicked()
    {
        string scenarioId = MatchSettings.scenarioId;
        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            Debug.LogWarning("[SequenceManager] Replay Tutorial clicked with no current scenario.");
            return;
        }

        lessonDialogTapGuard = LessonDialogTapGuard.WaitForPointerRelease;
        HideCompletionPanel();
        if (gameMaster != null)
        {
            gameMaster.StartCoroutine(gameMaster.RestartTutorialScenario(scenarioId));
        }
    }

    private IEnumerator ExecuteLoadMap(int stepIndex, SequenceStepDto step)
    {
        if (string.IsNullOrWhiteSpace(step.mapType) || step.mapNum <= 0)
        {
            LogStepError(stepIndex, "loadMap requires mapType and mapNum > 0.");
            yield break;
        }

        if (gameMaster == null)
        {
            LogStepError(stepIndex, "loadMap failed: gameMaster is not assigned.");
            yield break;
        }

        int version = step.mapVersion > 0 ? step.mapVersion : 1;
        yield return gameMaster.EnsureMapLoadedForSequence(step.mapType.Trim(), step.mapNum, version);
    }

    private IEnumerator ExecuteGuideClick(string sequenceId, int stepIndex, SequenceStepDto step)
    {
        if (!string.IsNullOrWhiteSpace(step.text))
        {
            yield return PresentDialogueStep(sequenceId, stepIndex, step);
        }

        TargetDto target = step.target;
        if (target == null)
        {
            LogStepError(stepIndex, "guideClick missing target.");
            yield break;
        }

        if (string.IsNullOrWhiteSpace(target.uiTarget)
            && cameraManager != null
            && TryResolveCameraFocusWorldPosition(target, out Vector2 focusWorldPos))
        {
            float moveDuration = step.durationMs > 0 ? step.durationMs / 1000f : 0.5f;
            yield return cameraManager.MoveToAndWait(focusWorldPos, moveDuration);
        }

        BeginGuidedClickGate(target);

        if (!string.IsNullOrWhiteSpace(target.uiTarget))
        {
            yield return WaitForUiClick(
                stepIndex,
                target.uiTarget,
                step.timeoutMs,
                target,
                step.clearHighlightOnComplete);
        }
        else
        {
            yield return WaitForGameplayClick(
                stepIndex,
                target,
                step.timeoutMs,
                step.clearHighlightOnComplete);
        }

        EndGuidedClickGate();
    }

    private IEnumerator ExecuteGuideProduce(string sequenceId, int stepIndex, SequenceStepDto step)
    {
        if (string.IsNullOrWhiteSpace(step.unitType))
        {
            LogStepError(stepIndex, "guideProduce requires unitType.");
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(step.text))
        {
            yield return PresentDialogueStep(sequenceId, stepIndex, step);
        }

        yield return WaitForProductionClick(
            stepIndex,
            step.unitType.Trim(),
            step.timeoutMs,
            step.clearHighlightOnComplete);
    }

    private IEnumerator ExecuteEndPlayerTurn(int stepIndex, SequenceStepDto step)
    {
        int player = step.player > 0 ? step.player : 1;
        if (GameMaster.playerTurn != player)
        {
            LogStepError(stepIndex, $"endPlayerTurn expected player {player} but current is {GameMaster.playerTurn}.");
            yield break;
        }

        if (step.waitForClick)
        {
            string endTurnKey = string.IsNullOrWhiteSpace(step.endTurnUiTarget) ? "endTurnButton" : step.endTurnUiTarget;
            int playerBeforeEndTurn = GameMaster.playerTurn;

            sequenceCharacterPortrait.SetActive(false);
            TargetDto endTurnTarget = new TargetDto { uiTarget = endTurnKey };
            BeginGuidedClickGate(endTurnTarget);
            yield return WaitForUiClick(stepIndex, endTurnKey, step.timeoutMs, endTurnTarget, true);
            EndGuidedClickGate();
            sequenceCharacterPortrait.SetActive(true);

            if (GameMaster.playerTurn == playerBeforeEndTurn)
            {
                gameMaster.endTurnConfirmCard.SetActive(false);
                gameMaster.InitiateEndTurn();
            }

            yield return WaitForTurnAdvanceFrom(playerBeforeEndTurn, stepIndex);
        }
        else
        {
            gameMaster.endTurnConfirmCard.SetActive(false);
            gameMaster.InitiateEndTurn();
        }

        yield return gameMaster.WaitForTurnCardAnimation();
    }

    IEnumerator WaitForTurnAdvanceFrom(int fromPlayer, int stepIndex)
    {
        const float timeoutSeconds = 60f;
        float elapsed = 0f;
        while (GameMaster.playerTurn == fromPlayer && elapsed < timeoutSeconds)
        {
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (GameMaster.playerTurn == fromPlayer)
        {
            LogStepError(stepIndex, $"endPlayerTurn timed out waiting for player {fromPlayer} to end their turn.");
        }
    }

    void BeginGuidedClickGate(TargetDto target, Selectable allowedSelectableOverride = null)
    {
        EndGuidedClickGate();
        guidedClickGateActive = true;

        Selectable allowedSelectable = allowedSelectableOverride;
        string allowedUiKey = target != null ? target.uiTarget : null;
        if (allowedSelectable == null && !string.IsNullOrWhiteSpace(allowedUiKey))
        {
            TryGetUiSelectable(allowedUiKey, out allowedSelectable);
        }

        if (uiGateScanRoot != null)
        {
            Selectable[] selectables = uiGateScanRoot.GetComponentsInChildren<Selectable>(true);
            for (int i = 0; i < selectables.Length; i++)
            {
                Selectable selectable = selectables[i];
                if (selectable == null)
                {
                    continue;
                }

                if (IsUnderTransform(selectable.transform, priorityUiRoot))
                {
                    continue;
                }

                if (allowedSelectable != null && selectable == allowedSelectable)
                {
                    selectable.interactable = true;
                    continue;
                }

                gatedSelectableStates.Add(new SavedSelectableState
                {
                    selectable = selectable,
                    interactable = selectable.interactable
                });
                selectable.interactable = false;
            }
        }
        else
        {
            DisableBoundSelectablesExcept(allowedSelectable);
        }

        if (allowedSelectable != null && !IsUnderTransform(allowedSelectable.transform, uiGateScanRoot))
        {
            allowedSelectable.interactable = true;
        }

        if (!string.IsNullOrWhiteSpace(allowedUiKey)
            && allowedUiKey == "endTurnButton"
            && gameMaster.endTurnButton != null)
        {
            gameMaster.endTurnButton.interactable = true;
        }
    }

    void EndGuidedClickGate()
    {
        guidedClickGateActive = false;

        for (int i = 0; i < gatedSelectableStates.Count; i++)
        {
            SavedSelectableState saved = gatedSelectableStates[i];
            if (saved.selectable != null)
            {
                saved.selectable.interactable = saved.interactable;
            }
        }

        gatedSelectableStates.Clear();
    }

    static bool IsUnderTransform(Transform child, Transform ancestor)
    {
        if (child == null || ancestor == null)
        {
            return false;
        }

        return child == ancestor || child.IsChildOf(ancestor);
    }

    void DisableBoundSelectablesExcept(Selectable allowedSelectable)
    {
        string[] keys =
        {
            "endTurnButton", "attackButton", "captureButton", "undoButton", "exitButton"
        };

        for (int i = 0; i < keys.Length; i++)
        {
            if (!TryGetUiSelectable(keys[i], out Selectable selectable) || selectable == null)
            {
                continue;
            }

            if (allowedSelectable != null && selectable == allowedSelectable)
            {
                selectable.interactable = true;
                continue;
            }

            gatedSelectableStates.Add(new SavedSelectableState
            {
                selectable = selectable,
                interactable = selectable.interactable
            });
            selectable.interactable = false;
        }
    }

    private IEnumerator WaitForDurationMs(int durationMs)
    {
        if (durationMs <= 0)
        {
            yield break;
        }

        yield return new WaitForSeconds(durationMs / 1000f);
    }

    /// <summary>
    /// Presents a dialogue step's text, paginating it through the dialog panel.
    /// Authors can insert <c>&lt;page/&gt;</c> (or the JSON form-feed escape <c>\f</c>)
    /// for deliberate page breaks; the engine also auto-paginates anything that
    /// overflows the dialog rect so text is never silently truncated.
    /// </summary>
    private IEnumerator PresentDialogueStep(string sequenceId, int stepIndex, SequenceStepDto step)
    {
        bool hasText = !string.IsNullOrWhiteSpace(step.text);

        if (hasText && sequenceDialogText != null)
        {
            if (sequenceGlobalCanvas != null)
            {
                sequenceGlobalCanvas.SetActive(true);
            }

            EnsureDialogTextPaged();

            string normalized = NormalizeDialogueText(step.text);
            bool hasExplicitBreak = normalized.IndexOf("<page>", StringComparison.Ordinal) >= 0;

            sequenceDialogText.text = normalized;
            sequenceDialogText.pageToDisplay = 1;
            sequenceDialogText.maxVisibleCharacters = int.MaxValue;
            sequenceDialogText.ForceMeshUpdate();

            RefreshSkipDialogButton();

            int pageCount = 1;
            if (sequenceDialogText.textInfo != null)
            {
                pageCount = Mathf.Max(1, sequenceDialogText.textInfo.pageCount);
            }

            if (pageCount > 1 && !hasExplicitBreak)
            {
                Debug.LogWarning(
                    $"[SequenceManager] sequence={sequenceId} step={stepIndex} dialogue auto-paginated into {pageCount} pages without explicit <page/> markers. Consider adding deliberate breaks for pacing.");
            }

            for (int page = 1; page <= pageCount; page++)
            {
                if (sequenceSkippedRequested)
                {
                    yield break;
                }

                if (enableDialogueTyping)
                {
                    yield return TypeRevealDialoguePage(page);
                }
                else
                {
                    ShowDialoguePageInstant(page);
                }

                if (sequenceSkippedRequested)
                {
                    yield break;
                }

                bool isLastPage = page == pageCount;
                bool waitThisPage = !isLastPage || step.waitForContinue;

                if (waitThisPage)
                {
                    yield return WaitForDialogueContinue();
                }
            }

            sequenceDialogText.maxVisibleCharacters = int.MaxValue;
            sequenceDialogText.ForceMeshUpdate();
        }
        else if (step.waitForContinue)
        {
            yield return WaitForDialogueContinue();
        }
    }

    /// <summary>
    /// Authoring sugar: normalize supported page-break authoring styles to TMP's native <c>&lt;page&gt;</c> rich-text tag.
    /// This avoids relying on a literal form-feed glyph being present in the active font asset.
    /// </summary>
    private static string NormalizeDialogueText(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return raw;
        }

        return raw
            .Replace("\f", "<page>")
            .Replace("<page/>", "<page>")
            .Replace("<page />", "<page>");
    }

    private void ShowDialoguePageInstant(int page)
    {
        if (sequenceDialogText == null)
        {
            return;
        }

        sequenceDialogText.pageToDisplay = page;
        sequenceDialogText.maxVisibleCharacters = int.MaxValue;
        sequenceDialogText.ForceMeshUpdate();
    }

    /// <summary>
    /// Reveals the requested dialogue page character-by-character. A tap during typing completes
    /// the current page immediately; a separate tap is still required to advance afterward.
    /// </summary>
    private IEnumerator TypeRevealDialoguePage(int page)
    {
        if (sequenceDialogText == null)
        {
            yield break;
        }

        sequenceDialogText.pageToDisplay = page;
        sequenceDialogText.ForceMeshUpdate();

        TMP_TextInfo textInfo = sequenceDialogText.textInfo;
        if (textInfo == null || textInfo.pageCount <= 0)
        {
            yield break;
        }

        int pageIndex = page - 1;
        if (pageIndex < 0 || pageIndex >= textInfo.pageCount)
        {
            yield break;
        }

        TMP_PageInfo pageInfo = textInfo.pageInfo[pageIndex];
        int pageStart = pageInfo.firstCharacterIndex;
        int pageEnd = pageInfo.lastCharacterIndex;

        if (pageEnd < pageStart)
        {
            yield break;
        }

        sequenceDialogText.maxVisibleCharacters = pageStart;
        sequenceDialogText.ForceMeshUpdate();

        bool skipTypingRequested = false;

        BeginDialogContinueMode(() => skipTypingRequested = true);
        SetPortraitTalking(true);

        try
        {
            for (int visibleCount = pageStart + 1; visibleCount <= pageEnd + 1; visibleCount++)
            {
                if (sequenceSkippedRequested || skipTypingRequested)
                {
                    sequenceDialogText.maxVisibleCharacters = pageEnd + 1;
                    sequenceDialogText.ForceMeshUpdate();
                    yield break;
                }

                sequenceDialogText.maxVisibleCharacters = visibleCount;

                int charIndex = visibleCount - 1;
                char currentChar = textInfo.characterInfo[charIndex].character;
                char? nextChar = charIndex < pageEnd
                    ? textInfo.characterInfo[charIndex + 1].character
                    : (char?)null;

                float delay = GetDialogueTypingDelay(currentChar, nextChar);
                if (delay > 0f)
                {
                    float elapsed = 0f;
                    while (elapsed < delay)
                    {
                        if (sequenceSkippedRequested || skipTypingRequested)
                        {
                            sequenceDialogText.maxVisibleCharacters = pageEnd + 1;
                            sequenceDialogText.ForceMeshUpdate();
                            yield break;
                        }

                        elapsed += Time.deltaTime;
                        yield return null;
                    }
                }
            }
        }
        finally
        {
            SetPortraitTalking(false);
            EndDialogContinueMode();
        }
    }

    private void SetPortraitTalking(bool talking)
    {
        if (sequenceCharacterPortraitAnimator != null)
        {
            sequenceCharacterPortraitAnimator.SetBool(sequenceCharacterPortraitAnimateTalk, talking);
        }
    }

    private float GetDialogueTypingDelay(char currentChar, char? nextChar)
    {
        if (currentChar == '.')
        {
            return dialoguePauseSpeed;
        }

        if (currentChar == ',')
        {
            return dialoguePauseSpeed * 0.25f;
        }

        if (currentChar == ';')
        {
            return dialoguePauseSpeed;
        }

        if (nextChar.HasValue && currentChar == '\n' && nextChar.Value != '\n')
        {
            return dialoguePauseSpeed;
        }

        if (nextChar.HasValue && currentChar == '\n' && nextChar.Value == '\n')
        {
            return 0f;
        }

        if (nextChar.HasValue && currentChar == ' ' && nextChar.Value == '.')
        {
            return 0f;
        }

        return dialogueTypingSpeed;
    }

    /// <summary>
    /// Force the dialog TMP component into Page overflow mode so <see cref="TMP_Text.pageToDisplay"/>
    /// and <c>textInfo.pageCount</c> are meaningful. Idempotent.
    /// </summary>
    private void EnsureDialogTextPaged()
    {
        if (sequenceDialogText == null)
        {
            return;
        }

        if (sequenceDialogText.overflowMode != TextOverflowModes.Page)
        {
            sequenceDialogText.overflowMode = TextOverflowModes.Page;
        }
    }

    private void ExecuteSpawnUnit(int stepIndex, SequenceStepDto step)
    {
        if (!TryResolveTargetPosition(step.at, out Vector2Int spawnPos))
        {
            LogStepError(stepIndex, "spawnUnit missing valid 'at' target.");
            return;
        }

        int owner = step.owner <= 0 ? GameMaster.playerTurn : step.owner;
        int ownerProgeny = gameMaster.GetPlayerProgeny((byte)owner);
        BaseUnit prefab = PrefabManager.GetBaseUnitFromName(step.unitType, ownerProgeny);
        if (prefab == null)
        {
            LogStepError(stepIndex, $"spawnUnit could not resolve prefab for unitType='{step.unitType}'.");
            return;
        }

        BaseUnit unit = gameMaster.GetInstantiateUnit(prefab, spawnPos, owner);
        unit.SetNonExhausted(true);

        if (!string.IsNullOrWhiteSpace(step.unitId))
        {
            unit.sequenceId = step.unitId;
            unitRefs[step.unitId] = unit;
        }
    }

    private void ExecuteMoveUnit(int stepIndex, SequenceStepDto step)
    {
        BaseUnit unit = ResolveUnit(step);
        if (unit == null)
        {
            LogStepError(stepIndex, "moveUnit could not resolve source unit.");
            return;
        }

        if (!TryResolveTargetPosition(step.to, out Vector2Int destination))
        {
            LogStepError(stepIndex, "moveUnit missing valid 'to' target.");
            return;
        }

        masterGrid.SetSelectedUnit(unit);
        masterGrid.PrepareMovementSearch(unit, unit.movementRange, 0);
        if (!masterGrid.IsCellReachable(destination, unit.movementRange))
        {
            LogStepError(stepIndex, $"moveUnit destination {destination} is not reachable within movement range.");
            return;
        }

        masterGrid.MoveSelectedUnit(destination);
    }

    private IEnumerator ExecuteCapture(int stepIndex, SequenceStepDto step)
    {
        BaseUnit unit = ResolveUnit(step);
        if (unit == null)
        {
            LogStepError(stepIndex, "CaptureStructure could not resolve unit.");
            yield break;
        }

        BaseStructure structure = null;
        if (!string.IsNullOrWhiteSpace(step.structureId)
            && TryResolveStructureBySequenceId(step.structureId, out BaseStructure mappedStructure))
        {
            structure = mappedStructure;
        }

        if (structure == null && TryResolveTargetPosition(step.at, out Vector2Int atPos))
        {
            structure = masterGrid.WhatStructureIsInThisLocation(atPos);
        }

        if (structure == null)
        {
            LogStepError(stepIndex, "CaptureStructure target structure not found.");
            yield break;
        }

        masterGrid.SetSelectedUnit(unit);
        yield return masterGrid.CaptureStructure(structure);
    }

    private void SetInputLock(bool locked, string reason)
    {
        inputLocked = locked;
        if (locked)
        {
            gameMaster.endTurnButton.interactable = false;
        }
        else
        {
            gameMaster.EndTurnButtonSwitch();
        }

        Debug.Log($"[SequenceManager] Input lock set to {locked}. reason='{reason}'");
    }

    private void ExecuteSetPlayerResources(int stepIndex, SequenceStepDto step)
    {
        if (gameMaster == null)
        {
            LogStepError(stepIndex, "setPlayerResources failed: gameMaster is not assigned.");
            return;
        }

        int player = step.player > 0 ? step.player : 1;
        gameMaster.SetPlayerResourcesTo(player, step.resources);
        Debug.Log($"[SequenceManager] setPlayerResources player={player} resources={step.resources}");
    }

    /// <summary>
    /// Sets fill color on the active StaticSprite of one or more units/structures (by sequenceId).
    /// Waits for structure WaitedSetColour and unit Start/ApplyInitialPlayerVisuals, then applies twice
    /// so late Start() colour resets cannot leave player-0 units white.
    /// </summary>
    private IEnumerator ExecuteSetPieceFillColor(int stepIndex, SequenceStepDto step)
    {
        // Structures: WaitedSetColour. Units: BaseUnit.Start → ApplyInitialPlayerVisuals (player 0 → white).
        yield return null;
        yield return null;

        Color fillColor = new Color32(
            (byte)Mathf.Clamp(step.colorR, 0, 255),
            (byte)Mathf.Clamp(step.colorG, 0, 255),
            (byte)Mathf.Clamp(step.colorB, 0, 255),
            (byte)Mathf.Clamp(step.colorA, 0, 255));

        List<TargetDto> targets = CollectFillColorTargets(step);
        if (targets.Count == 0)
        {
            LogStepError(stepIndex, "setPieceFillColor missing target(s).");
            yield break;
        }

        RebuildMapPieceRefs();
        ApplyPieceFillColors(stepIndex, targets, fillColor);

        // Re-apply after another frame in case unit Start ran after the first pass.
        yield return null;
        RebuildMapPieceRefs();
        ApplyPieceFillColors(stepIndex, targets, fillColor);
    }

    static List<TargetDto> CollectFillColorTargets(SequenceStepDto step)
    {
        List<TargetDto> targets = new List<TargetDto>();
        if (step.targets != null && step.targets.Count > 0)
        {
            targets.AddRange(step.targets);
        }
        else if (step.target != null)
        {
            targets.Add(step.target);
        }
        else if (!string.IsNullOrWhiteSpace(step.unitId))
        {
            targets.Add(new TargetDto { unitId = step.unitId });
        }
        else if (!string.IsNullOrWhiteSpace(step.structureId))
        {
            targets.Add(new TargetDto { structureId = step.structureId });
        }

        return targets;
    }

    void ApplyPieceFillColors(int stepIndex, List<TargetDto> targets, Color fillColor)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            TargetDto target = targets[i];
            if (target == null)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(target.unitId))
            {
                if (TryResolveUnitBySequenceId(target.unitId, out BaseUnit unit))
                {
                    ApplyUnitFillColor(unit, fillColor);
                }
                else
                {
                    LogStepError(stepIndex, $"setPieceFillColor could not resolve unit '{target.unitId}'.");
                }

                continue;
            }

            if (!string.IsNullOrWhiteSpace(target.structureId))
            {
                if (TryResolveStructureBySequenceId(target.structureId, out BaseStructure structure))
                {
                    ApplyStructureFillColor(structure, fillColor);
                }
                else
                {
                    LogStepError(stepIndex, $"setPieceFillColor could not resolve structure '{target.structureId}'.");
                }
            }
        }
    }

    static void ApplyUnitFillColor(BaseUnit unit, Color fillColor)
    {
        if (unit == null)
        {
            return;
        }

        if (unit.spriteContainer != null)
        {
            unit.spriteContainer.SetFillColor(fillColor);
        }

        // Some prefabs expose the fill renderer on the unit as well as StaticSprite.
        if (unit.spriteFillSR != null)
        {
            unit.spriteFillSR.color = fillColor;
        }
    }

    static void ApplyStructureFillColor(BaseStructure structure, Color fillColor)
    {
        if (structure is Structure_Command command)
        {
            if (command.lowerSpriteContainer != null)
            {
                command.lowerSpriteContainer.SetFillColor(fillColor);
            }

            if (command.upperSpriteContainer != null)
            {
                command.upperSpriteContainer.SetFillColor(fillColor);
            }

            return;
        }

        if (structure.TryGetActiveFillStaticSprite(out StaticSprite sprite))
        {
            sprite.SetFillColor(fillColor);
        }
    }

    private IEnumerator WaitForGameplayClick(
        int stepIndex,
        TargetDto expectedTarget,
        int timeoutMs,
        bool clearHintWhenDone = true)
    {
        if (expectedTarget == null)
        {
            LogStepError(stepIndex, "requireClick missing target.");
            yield break;
        }

        if (!TryResolveGameplayClickExpectation(stepIndex, expectedTarget, out GameplayClickExpectation expectation))
        {
            yield break;
        }

        if (!guidedClickGateActive)
        {
            BeginGuidedClickGate(expectedTarget);
        }

        expectedGameplayClick = expectation;
        waitingForGameplayClick = true;
        gameplayClickSatisfied = false;
        pendingGuideHighlightTarget = expectedTarget;
        pendingGuideHighlightStepIndex = stepIndex;
        guideClickHintHighlightActive = false;

        float timeout = timeoutMs > 0 ? timeoutMs / 1000f : -1f;
        float elapsed = 0f;

        while (!gameplayClickSatisfied)
        {
            if (timeout > 0f && elapsed >= timeout)
            {
                LogStepError(stepIndex, "requireClick timed out.");
                break;
            }

            elapsed += Time.deltaTime;
            yield return null;
        }

        waitingForGameplayClick = false;
        expectedGameplayClick = null;
        if (clearHintWhenDone)
        {
            ClearGuideClickHintHighlight();
        }

        pendingGuideHighlightTarget = null;
        pendingGuideHighlightStepIndex = -1;
    }

    void TryStartGuideClickHintHighlight()
    {
        if (!guidedClickGateActive || guideClickHintHighlightActive || pendingGuideHighlightTarget == null)
        {
            return;
        }

        guideClickHintHighlightActive = true;
        ApplyHighlightForTarget(pendingGuideHighlightStepIndex, pendingGuideHighlightTarget, true);
    }

    void ClearGuideClickHintHighlight()
    {
        if (!guideClickHintHighlightActive || pendingGuideHighlightTarget == null)
        {
            guideClickHintHighlightActive = false;
            return;
        }

        ApplyHighlightForTarget(pendingGuideHighlightStepIndex, pendingGuideHighlightTarget, false);
        guideClickHintHighlightActive = false;
    }

    private bool TryResolveGameplayClickExpectation(int stepIndex, TargetDto target, out GameplayClickExpectation expectation)
    {
        expectation = new GameplayClickExpectation();
        if (target == null)
        {
            LogStepError(stepIndex, "requireClick target is null.");
            return false;
        }

        string targetDescription = DescribeTargetDto(target);

        if (!string.IsNullOrWhiteSpace(target.unitId))
        {
            if (TryResolveUnitBySequenceId(target.unitId, out BaseUnit unit))
            {
                expectation.unit = unit;
                return true;
            }

            LogStepError(stepIndex,
                $"requireClick could not resolve unitId '{target.unitId}'. " +
                $"Registered unit sequenceIds ({unitRefs.Count}): {FormatSequenceIdList(unitRefs.Keys)}. " +
                $"masterGrid={(masterGrid != null ? "assigned" : "null")}, " +
                $"playerUnits={(MasterGrid.playerUnits != null ? MasterGrid.playerUnits.Length + " players" : "null")}. " +
                $"Target fields: {targetDescription}");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(target.structureId))
        {
            if (TryResolveStructureBySequenceId(target.structureId, out BaseStructure structureById))
            {
                expectation.structure = structureById;
                return true;
            }

            LogStepError(stepIndex,
                $"requireClick could not resolve structureId '{target.structureId}'. " +
                $"Registered structure sequenceIds ({structureRefs.Count}): {FormatSequenceIdList(structureRefs.Keys)}. " +
                $"masterGrid={(masterGrid != null ? "assigned" : "null")}. " +
                $"Target fields: {targetDescription}");
            return false;
        }

        if (masterGrid == null)
        {
            LogStepError(stepIndex,
                $"requireClick could not resolve tile ({target.x},{target.y}) because masterGrid is not assigned. " +
                $"Target fields: {targetDescription}");
            return false;
        }

        Vector2Int tile = new Vector2Int(target.x, target.y);
        if (TryResolveTileOccupant(tile, target.clickKind, out BaseUnit unitAtTile, out BaseStructure structureAtTile, out ClickableObject clickableAtTile))
        {
            expectation.unit = unitAtTile;
            expectation.structure = structureAtTile;
            expectation.clickable = clickableAtTile;
            return true;
        }

        TargetClickKind clickKind = TargetClickKindParser.Parse(target.clickKind);
        string clickKindHint = clickKind == TargetClickKind.Auto
            ? "Hint: use unitId/structureId, clickKind (unit/structure/movement), or a tile with a visible piece or move overlay."
            : $"Hint: no '{TargetClickKindParser.Describe(clickKind)}' occupant at this tile — check coordinates or clickKind.";

        LogStepError(stepIndex,
            $"requireClick could not resolve tile ({target.x},{target.y}): " +
            $"no matching occupant found (clickKind={TargetClickKindParser.Describe(clickKind)}). " +
            $"inBounds={masterGrid.IsInBounds(tile)}, gridSize=({masterGrid.gridX},{masterGrid.gridY}). " +
            $"Target fields: {targetDescription}. " +
            clickKindHint);
        return false;
    }

    private IEnumerator WaitForUiClick(
        int stepIndex,
        string uiTarget,
        int timeoutMs,
        TargetDto highlightTarget = null,
        bool clearHintWhenDone = true)
    {
        if (!TryGetUiSelectable(uiTarget, out Selectable selectable))
        {
            LogStepError(stepIndex, $"requireUiClick failed, missing UI key '{uiTarget}'.");
            yield break;
        }

        Button button = selectable as Button;
        if (button == null)
        {
            LogStepError(stepIndex, $"requireUiClick target '{uiTarget}' is not a Button.");
            yield break;
        }

        bool clicked = false;
        UnityEngine.Events.UnityAction listener = () => clicked = true;
        button.onClick.AddListener(listener);

        TargetDto guideTarget = highlightTarget ?? new TargetDto { uiTarget = uiTarget };
        pendingGuideHighlightTarget = guideTarget;
        pendingGuideHighlightStepIndex = stepIndex;
        guideClickHintHighlightActive = false;

        float timeout = timeoutMs > 0 ? timeoutMs / 1000f : -1f;
        float elapsed = 0f;
        bool pressedOutsideTarget = false;
        while (!clicked)
        {
            if (TryGetPointerPressedScreenPosition(out Vector2 pressPosition))
            {
                pressedOutsideTarget = !IsPointerOverUiTarget(button, pressPosition);
            }

            // Judge on release: the button's onClick fires then, so a correct click is never flashed.
            if (pressedOutsideTarget && IsPointerReleasedThisFrame())
            {
                pressedOutsideTarget = false;
                yield return null; // let onClick run if it is going to
                if (clicked)
                {
                    break;
                }

                TryStartGuideClickHintHighlight();
            }

            if (timeout > 0f && elapsed >= timeout)
            {
                LogStepError(stepIndex, $"requireUiClick timed out for '{uiTarget}'.");
                break;
            }

            elapsed += Time.deltaTime;
            yield return null;
        }

        button.onClick.RemoveListener(listener);
        if (clearHintWhenDone)
        {
            ClearGuideClickHintHighlight();
        }

        pendingGuideHighlightTarget = null;
        pendingGuideHighlightStepIndex = -1;
        EndGuidedClickGate();
    }

    private IEnumerator WaitForProductionClick(
        int stepIndex,
        string unitType,
        int timeoutMs,
        bool clearHintWhenDone = true)
    {
        if (gameMaster == null || gameMaster.productionPanel == null)
        {
            LogStepError(stepIndex, "guideProduce failed: productionPanel is not assigned.");
            yield break;
        }

        MenuProductionPanel productionPanel = gameMaster.productionPanel;
        MenuProductionButton productionButton = null;
        const float findTimeoutSeconds = 30f;
        float findElapsed = 0f;
        while (productionButton == null && findElapsed < findTimeoutSeconds)
        {
            if (productionPanel.TryGetActiveProductionButton(unitType, out productionButton))
            {
                break;
            }

            findElapsed += Time.deltaTime;
            yield return null;
        }

        if (productionButton == null)
        {
            LogStepError(stepIndex, $"guideProduce could not find active production button for unitType='{unitType}'.");
            yield break;
        }

        Button button = productionButton.GetComponent<Button>();
        if (button == null)
        {
            LogStepError(stepIndex, $"guideProduce target '{unitType}' is not a Button.");
            yield break;
        }

        string highlightKey = $"prod:{unitType}";
        waitingForProductionClick = true;
        expectedProductionUnitType = unitType;
        BeginGuidedClickGate(null, button);
        ApplyGameObjectUiHighlight(stepIndex, highlightKey, productionButton.gameObject, true);

        bool clicked = false;
        UnityEngine.Events.UnityAction listener = () => clicked = true;
        button.onClick.AddListener(listener);

        float timeout = timeoutMs > 0 ? timeoutMs / 1000f : -1f;
        float elapsed = 0f;
        bool pressedOutsideTarget = false;
        while (!clicked)
        {
            if (TryGetPointerPressedScreenPosition(out Vector2 pressPosition))
            {
                pressedOutsideTarget = !IsPointerOverUiTarget(button, pressPosition);
            }

            if (pressedOutsideTarget && IsPointerReleasedThisFrame())
            {
                pressedOutsideTarget = false;
                yield return null; // let onClick run if it is going to
                if (clicked)
                {
                    break;
                }

                ApplyGameObjectUiHighlight(stepIndex, highlightKey, productionButton.gameObject, true);
            }

            if (timeout > 0f && elapsed >= timeout)
            {
                LogStepError(stepIndex, $"guideProduce timed out for unitType='{unitType}'.");
                break;
            }

            elapsed += Time.deltaTime;
            yield return null;
        }

        button.onClick.RemoveListener(listener);
        if (clearHintWhenDone)
        {
            ApplyGameObjectUiHighlight(stepIndex, highlightKey, productionButton.gameObject, false);
        }

        waitingForProductionClick = false;
        expectedProductionUnitType = null;
        EndGuidedClickGate();
    }

    static bool TryGetPointerPressedScreenPosition(out Vector2 screenPosition)
    {
        screenPosition = default;
        if (Touchscreen.current != null && Touchscreen.current.primaryTouch.press.wasPressedThisFrame)
        {
            screenPosition = Touchscreen.current.primaryTouch.position.ReadValue();
            return true;
        }

        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            screenPosition = Mouse.current.position.ReadValue();
            return true;
        }

        return false;
    }

    static bool IsPointerReleasedThisFrame()
    {
        return (Touchscreen.current != null && Touchscreen.current.primaryTouch.press.wasReleasedThisFrame)
            || (Mouse.current != null && Mouse.current.leftButton.wasReleasedThisFrame);
    }

    static bool IsPointerOverUiTarget(Button targetButton, Vector2 screenPosition)
    {
        if (targetButton == null || EventSystem.current == null)
        {
            return false;
        }

        PointerEventData eventData = new PointerEventData(EventSystem.current) { position = screenPosition };
        var results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(eventData, results);
        Transform targetTransform = targetButton.transform;
        for (int i = 0; i < results.Count; i++)
        {
            if (results[i].gameObject != null && results[i].gameObject.transform.IsChildOf(targetTransform))
            {
                return true;
            }
        }

        return false;
    }

    private void ApplyUiInteractable(int stepIndex, SequenceStepDto step)
    {
        if (step.uiTargets == null || step.uiTargets.Count == 0)
        {
            LogStepError(stepIndex, "setUiInteractable requires uiTargets.");
            return;
        }

        HashSet<string> targetSet = new HashSet<string>(step.uiTargets);
        bool enable = step.mode == "allowOnly";
        SetUiBindingsInteractable(targetSet, enable);
    }

    private void ApplyHighlightForTarget(int stepIndex, TargetDto target, bool enabled)
    {
        if (target == null)
        {
            LogStepError(stepIndex, "highlightTarget missing target.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(target.uiTarget))
        {
            ApplyUiHighlight(stepIndex, target.uiTarget, enabled);
            return;
        }

        // One map highlight at a time (faction showcase tours, etc.).
        if (enabled)
        {
            ClearMapPieceHighlights();
        }

        if (!string.IsNullOrWhiteSpace(target.unitId) && TryResolveUnitBySequenceId(target.unitId, out BaseUnit unit))
        {
            ApplyUnitHighlight(unit, enabled);
            return;
        }

        if (!string.IsNullOrWhiteSpace(target.structureId)
            && TryResolveStructureBySequenceId(target.structureId, out BaseStructure structureById))
        {
            ApplyStructureHighlight(structureById, enabled);
            return;
        }

        Vector2Int tile = new Vector2Int(target.x, target.y);
        if (masterGrid != null
            && TryResolveTileOccupant(tile, target.clickKind, out BaseUnit unitAtTile, out BaseStructure structureAtTile, out ClickableObject clickableAtTile))
        {
            if (clickableAtTile != null)
            {
                ApplyClickableHighlight(clickableAtTile, enabled);
                return;
            }

            if (structureAtTile != null)
            {
                ApplyStructureHighlight(structureAtTile, enabled);
                return;
            }

            if (unitAtTile != null)
            {
                ApplyUnitHighlight(unitAtTile, enabled);
                return;
            }
        }

        if (enabled)
        {
            highlightedTilePos = tile;
            if (cameraManager != null)
            {
                cameraManager.SetPosition(tile, 0.5f);
            }
        }
        else if (highlightedTilePos.HasValue && highlightedTilePos.Value == tile)
        {
            highlightedTilePos = null;
        }
    }

    private void ApplyUiHighlight(int stepIndex, string uiTarget, bool enabled)
    {
        if (!TryGetUiObject(uiTarget, out GameObject targetObject))
        {
            LogStepError(stepIndex, $"highlightTarget failed, missing UI key '{uiTarget}'.");
            return;
        }

        ApplyGameObjectUiHighlight(stepIndex, uiTarget, targetObject, enabled);
    }

    private void ApplyGameObjectUiHighlight(int stepIndex, string highlightKey, GameObject targetObject, bool enabled)
    {
        if (enabled)
        {
            if (uiHighlightCoroutines.ContainsKey(highlightKey))
            {
                return;
            }

            if (!TryCollectUiHighlightTargets(targetObject, out List<UiHighlightFlashTarget> targets))
            {
                LogStepError(stepIndex, $"highlightTarget failed, no flashable graphics on '{highlightKey}'.");
                return;
            }

            uiHighlightTargets[highlightKey] = targets;
            highlightedUiTargets.Add(highlightKey);
            uiHighlightCoroutines[highlightKey] = StartCoroutine(UiHighlightFlashCoroutine(highlightKey, targets));
        }
        else
        {
            StopUiHighlight(highlightKey);
            highlightedUiTargets.Remove(highlightKey);
        }
    }

    const int UiTutorialHighlightFlashCount = 3;
    const float UiTutorialHighlightFlashStepSeconds = 0.2f;
    const float UiTutorialHighlightLoopPauseSeconds = 1.5f;

    sealed class UiHighlightFlashTarget
    {
        public Graphic graphic;
        public Color baseColor;
    }

    static bool TryCollectUiHighlightTargets(GameObject root, out List<UiHighlightFlashTarget> targets)
    {
        targets = new List<UiHighlightFlashTarget>();
        if (root == null)
        {
            return false;
        }

        Button button = root.GetComponent<Button>();
        Graphic buttonImage = button != null ? button.targetGraphic : null;
        if (buttonImage == null)
        {
            buttonImage = root.GetComponent<Graphic>();
        }

        if (buttonImage != null)
        {
            targets.Add(new UiHighlightFlashTarget
            {
                graphic = buttonImage,
                baseColor = buttonImage.color
            });
        }

        TMP_Text label = root.GetComponentInChildren<TMP_Text>(true);
        if (label != null && (buttonImage == null || label != buttonImage))
        {
            targets.Add(new UiHighlightFlashTarget
            {
                graphic = label,
                baseColor = label.color
            });
        }

        return targets.Count > 0;
    }

    IEnumerator UiHighlightFlashCoroutine(string uiTarget, List<UiHighlightFlashTarget> targets)
    {
        while (true)
        {
            for (int flash = 0; flash < UiTutorialHighlightFlashCount; flash++)
            {
                SetUiHighlightColors(targets, Color.white);
                yield return new WaitForSeconds(UiTutorialHighlightFlashStepSeconds);
                RestoreUiHighlightTargets(targets);
                yield return new WaitForSeconds(UiTutorialHighlightFlashStepSeconds);
            }

            yield return new WaitForSeconds(UiTutorialHighlightLoopPauseSeconds);
        }
    }

    static void SetUiHighlightColors(List<UiHighlightFlashTarget> targets, Color color)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            UiHighlightFlashTarget target = targets[i];
            if (target?.graphic != null)
            {
                target.graphic.color = color;
            }
        }
    }

    static void RestoreUiHighlightTargets(List<UiHighlightFlashTarget> targets)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            UiHighlightFlashTarget target = targets[i];
            if (target?.graphic != null)
            {
                target.graphic.color = target.baseColor;
            }
        }
    }

    void StopUiHighlight(string uiTarget)
    {
        if (uiHighlightCoroutines.TryGetValue(uiTarget, out Coroutine running) && running != null)
        {
            StopCoroutine(running);
        }

        uiHighlightCoroutines.Remove(uiTarget);

        if (uiHighlightTargets.TryGetValue(uiTarget, out List<UiHighlightFlashTarget> targets))
        {
            RestoreUiHighlightTargets(targets);
            uiHighlightTargets.Remove(uiTarget);
        }

        if (TryGetUiObject(uiTarget, out GameObject targetObject) && targetObject != null)
        {
            targetObject.transform.localScale = Vector3.one;
        }
    }

    private void ApplyUnitHighlight(BaseUnit unit, bool enabled)
    {
        if (unit == null)
        {
            return;
        }

        unit.SetTutorialHighlight(enabled);
        if (enabled)
        {
            highlightedUnits.Add(unit);
        }
        else
        {
            highlightedUnits.Remove(unit);
        }
    }

    private void ApplyStructureHighlight(BaseStructure structure, bool enabled)
    {
        if (structure == null)
        {
            return;
        }

        structure.SetTutorialHighlight(enabled);
        if (enabled)
        {
            highlightedStructures.Add(structure);
        }
        else
        {
            highlightedStructures.Remove(structure);
        }
    }

    private void ApplyClickableHighlight(ClickableObject clickable, bool enabled)
    {
        if (clickable is MovementSquare movementSquare)
        {
            movementSquare.SetTutorialHighlight(enabled);
            if (enabled)
            {
                highlightedMovementSquares.Add(movementSquare);
            }
            else
            {
                highlightedMovementSquares.Remove(movementSquare);
            }

            return;
        }

        if (clickable == null)
        {
            return;
        }
    }

    private void ClearMapPieceHighlights()
    {
        foreach (BaseUnit unit in new List<BaseUnit>(highlightedUnits))
        {
            if (unit != null)
            {
                unit.SetTutorialHighlight(false);
            }
        }

        highlightedUnits.Clear();

        foreach (BaseStructure structure in new List<BaseStructure>(highlightedStructures))
        {
            if (structure != null)
            {
                structure.SetTutorialHighlight(false);
            }
        }

        highlightedStructures.Clear();

        foreach (MovementSquare square in new List<MovementSquare>(highlightedMovementSquares))
        {
            if (square != null)
            {
                square.SetTutorialHighlight(false);
            }
        }

        highlightedMovementSquares.Clear();
        highlightedTilePos = null;
    }

    private void ClearAllHighlights()
    {
        foreach (string uiKey in new List<string>(highlightedUiTargets))
        {
            StopUiHighlight(uiKey);
        }

        highlightedUiTargets.Clear();
        uiHighlightCoroutines.Clear();
        uiHighlightTargets.Clear();

        ClearMapPieceHighlights();
    }

    private BaseUnit ResolveUnit(SequenceStepDto step)
    {
        if (!string.IsNullOrWhiteSpace(step.unitId) && TryResolveUnitBySequenceId(step.unitId, out BaseUnit mapped))
        {
            return mapped;
        }

        if (step.from != null && TryResolveTargetPosition(step.from, out Vector2Int sourcePos))
        {
            return masterGrid.WhatUnitIsInThisLocation(sourcePos);
        }

        return null;
    }

    private bool TryResolveTileOccupant(
        Vector2Int tile,
        string clickKind,
        out BaseUnit unit,
        out BaseStructure structure,
        out ClickableObject clickable)
    {
        unit = null;
        structure = null;
        clickable = null;

        if (masterGrid == null)
        {
            return false;
        }

        switch (TargetClickKindParser.Parse(clickKind))
        {
            case TargetClickKind.Unit:
                unit = masterGrid.WhatUnitIsInThisLocation(tile);
                return unit != null;

            case TargetClickKind.Structure:
                structure = masterGrid.WhatStructureIsInThisLocation(tile);
                return structure != null;

            case TargetClickKind.Movement:
                MovementSquare movementOnly = masterGrid.FindMovementSquareAt(tile);
                if (movementOnly != null)
                {
                    clickable = movementOnly;
                    return true;
                }

                return false;

            default:
                MovementSquare movementSquare = masterGrid.FindMovementSquareAt(tile);
                if (movementSquare != null)
                {
                    clickable = movementSquare;
                    return true;
                }

                structure = masterGrid.WhatStructureIsInThisLocation(tile);
                if (structure != null)
                {
                    return true;
                }

                unit = masterGrid.WhatUnitIsInThisLocation(tile);
                return unit != null;
        }
    }

    private bool TryResolveTargetPosition(TargetDto target, out Vector2Int pos)
    {
        pos = default;
        if (target == null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(target.unitId) && TryResolveUnitBySequenceId(target.unitId, out BaseUnit mappedUnit))
        {
            pos = mappedUnit.pos;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(target.structureId)
            && TryResolveStructureBySequenceId(target.structureId, out BaseStructure mappedStructure))
        {
            pos = mappedStructure.pos;
            return true;
        }

        pos = new Vector2Int(target.x, target.y);
        return true;
    }

    private bool TryResolveCameraFocusWorldPosition(TargetDto target, out Vector2 worldPos)
    {
        worldPos = default;
        if (target == null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(target.unitId) && TryResolveUnitBySequenceId(target.unitId, out BaseUnit mappedUnit))
        {
            worldPos = mappedUnit.transform.position;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(target.structureId)
            && TryResolveStructureBySequenceId(target.structureId, out BaseStructure mappedStructure))
        {
            worldPos = mappedStructure.transform.position;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(target.unitId) || !string.IsNullOrWhiteSpace(target.structureId))
        {
            return false;
        }

        worldPos = new Vector2(target.x, target.y);
        return true;
    }

    /// <summary>Index map units/structures with sequenceId after load or tutorial reload.</summary>
    public void RebuildMapPieceRefs()
    {
        unitRefs.Clear();
        structureRefs.Clear();

        if (masterGrid != null)
        {
            foreach (BaseStructure candidate in masterGrid.GetStructures(null))
            {
                if (candidate == null || string.IsNullOrWhiteSpace(candidate.sequenceId))
                {
                    continue;
                }

                structureRefs[candidate.sequenceId] = candidate;
            }
        }

        if (MasterGrid.playerUnits == null)
        {
            return;
        }

        for (int i = 0; i < MasterGrid.playerUnits.Length; i++)
        {
            List<BaseUnit> units = MasterGrid.playerUnits[i];
            if (units == null)
            {
                continue;
            }

            for (int j = 0; j < units.Count; j++)
            {
                BaseUnit candidate = units[j];
                if (candidate == null || string.IsNullOrWhiteSpace(candidate.sequenceId))
                {
                    continue;
                }

                unitRefs[candidate.sequenceId] = candidate;
            }
        }
    }

    private bool TryResolveStructureBySequenceId(string sequenceId, out BaseStructure structure)
    {
        structure = null;
        if (string.IsNullOrWhiteSpace(sequenceId))
        {
            return false;
        }

        if (structureRefs.TryGetValue(sequenceId, out BaseStructure mapped) && mapped != null)
        {
            structure = mapped;
            return true;
        }

        if (masterGrid == null)
        {
            return false;
        }

        foreach (BaseStructure candidate in masterGrid.GetStructures(null))
        {
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.sequenceId))
            {
                continue;
            }

            if (string.Equals(candidate.sequenceId, sequenceId, StringComparison.Ordinal))
            {
                structureRefs[sequenceId] = candidate;
                structure = candidate;
                return true;
            }
        }

        return false;
    }

    private bool TryResolveUnitBySequenceId(string sequenceId, out BaseUnit unit)
    {
        unit = null;
        if (string.IsNullOrWhiteSpace(sequenceId))
        {
            return false;
        }

        if (unitRefs.TryGetValue(sequenceId, out BaseUnit mapped) && mapped != null)
        {
            unit = mapped;
            return true;
        }

        if (MasterGrid.playerUnits == null)
        {
            return false;
        }

        for (int i = 0; i < MasterGrid.playerUnits.Length; i++)
        {
            List<BaseUnit> units = MasterGrid.playerUnits[i];
            if (units == null)
            {
                continue;
            }

            for (int j = 0; j < units.Count; j++)
            {
                BaseUnit candidate = units[j];
                if (candidate == null)
                {
                    continue;
                }

                if (string.Equals(candidate.sequenceId, sequenceId, StringComparison.Ordinal))
                {
                    unitRefs[sequenceId] = candidate;
                    unit = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Blocks until tap-to-continue anywhere on-screen (or dialog panel / portrait area) or Skip.</summary>
    private IEnumerator WaitForDialogueContinue()
    {
        if (sequenceGlobalCanvas == null)
        {
            LogStepError(-1, "waitForContinue failed: sequenceGlobalCanvas is not assigned.");
            yield break;
        }

        bool dialogAdvanceSignal = false;

        BeginDialogContinueMode(() => dialogAdvanceSignal = true);

        try
        {
            while (!dialogAdvanceSignal && !sequenceSkippedRequested)
            {
                yield return null;
            }
        }
        finally
        {
            EndDialogContinueMode();
        }
    }

    private void PrepareDialogInfrastructure()
    {
        if (dialogUiInfrastructureReady || sequenceGlobalCanvas == null)
        {
            return;
        }

        dialogUiInfrastructureReady = true;

        Transform dialogArrow = sequenceGlobalCanvas.transform.Find("Dialog Arrow");
        if (dialogArrow != null)
        {
            dialogArrowGraphicOptional = dialogArrow.GetComponent<Graphic>();
        }
    }

    private void TryRaiseDialogFullscreenTapAdvance()
    {
        if (!waitingForDialogContinue || sequenceSkippedRequested)
        {
            return;
        }

        if (lessonDialogTapGuard == LessonDialogTapGuard.WaitForPointerRelease
            || lessonDialogTapGuard == LessonDialogTapGuard.WaitForNewPress)
        {
            Debug.Log("[SequenceManager] Ignored lesson-transition click on the next dialog.");
            return;
        }

        if (lessonDialogTapGuard == LessonDialogTapGuard.Pressed)
        {
            lessonDialogTapGuard = LessonDialogTapGuard.Off;
        }

        Debug.Log("[SequenceManager] Dialogue continue (tap).");
        dialogAdvanceSignalRaise?.Invoke();
    }

    static bool PrimaryPointerBusyThisFrame()
    {
        Pointer pointer = Pointer.current;
        if (pointer == null)
        {
            return false;
        }

        return pointer.press.isPressed
            || pointer.press.wasPressedThisFrame
            || pointer.press.wasReleasedThisFrame;
    }

    static bool PrimaryPointerPressedThisFrame()
    {
        Pointer pointer = Pointer.current;
        return pointer != null && pointer.press.wasPressedThisFrame;
    }

    private void BeginDialogContinueMode(Action raiseAdvanceSignal)
    {
        PrepareDialogInfrastructure();
        dialogAdvanceSignalRaise = raiseAdvanceSignal;

        RefreshSkipDialogButton();

        if (sequenceDialogText != null)
        {
            savedTmpRaycast = sequenceDialogText.raycastTarget;
            sequenceDialogText.raycastTarget = false;
        }
        if (dialogArrowGraphicOptional != null)
        {
            dialogArrowStoredRaycast = dialogArrowGraphicOptional.raycastTarget;
            dialogArrowGraphicOptional.raycastTarget = false;
        }

        if (dialogFullscreenTapBlocker != null)
        {
            Button tapButton = dialogFullscreenTapBlocker.GetComponent<Button>();
            if (tapButton != null)
            {
                tapButton.interactable = true;
            }

            dialogFullscreenTapBlocker.transform.SetAsFirstSibling();
            dialogFullscreenTapBlocker.SetActive(true);
            RefreshSkipDialogButton();
        }
        else
        {
            Debug.LogWarning("[SequenceManager] dialogFullscreenTapBlocker is not assigned. Full-screen tap-to-continue will not work.");
        }

        waitingForDialogContinue = true;
    }

    private void EndDialogContinueMode()
    {
        dialogAdvanceSignalRaise = null;

        if (dialogFullscreenTapBlocker != null)
        {
            dialogFullscreenTapBlocker.SetActive(false);
        }

        waitingForDialogContinue = false;

        if (sequenceDialogText != null)
        {
            sequenceDialogText.raycastTarget = savedTmpRaycast;
        }

        if (dialogArrowGraphicOptional != null)
        {
            dialogArrowGraphicOptional.raycastTarget = dialogArrowStoredRaycast;
        }
    }

    private void TearDownSequencePresentation()
    {
        EndDialogContinueMode();
        ClearAllHighlights();

        sequenceSkippedRequested = false;

        if (inputLocked)
        {
            SetInputLock(false, "sequence_finished");
        }

        if (sequenceGlobalCanvas != null && sequenceGlobalCanvas.activeSelf && !completionPanelVisible)
        {
            sequenceGlobalCanvas.SetActive(false);
        }
    }

    /// <summary>
    /// Opens SequenceUIElements and DialogContainer so dialogue is ready as soon as a tutorial
    /// (or any sequence) starts — including after TearDown closed the canvas between lessons.
    /// </summary>
    void EnsureSequenceDialogOpen()
    {
        if (sequenceGlobalCanvas == null)
        {
            return;
        }

        sequenceGlobalCanvas.SetActive(true);

        Transform dialogContainer = sequenceGlobalCanvas.transform.Find("DialogContainer");
        if (dialogContainer != null)
        {
            dialogContainer.gameObject.SetActive(true);
        }
    }

    static bool IsTutorialMatch()
    {
        return MatchSettings.gameMode == MatchSettings.MatchGameMode.Tutorial;
    }

    void RefreshSkipDialogButton()
    {
        if (skipDialogButton == null)
        {
            return;
        }

        bool allowSkip = !IsTutorialMatch();
        skipDialogButton.gameObject.SetActive(allowSkip);
        if (!allowSkip)
        {
            return;
        }

        skipDialogButton.interactable = true;
        skipDialogButton.transform.SetAsLastSibling();
    }

    /// <summary>Wire from SkipDialogButton On Click in the Inspector.</summary>
    public void SkipDialogSequence()
    {
        if (IsTutorialMatch())
        {
            return;
        }

        Debug.Log("[SequenceManager] Skip dialog — terminating current sequence.");
        sequenceSkippedRequested = true;
        dialogAdvanceSignalRaise?.Invoke();
    }

    private void LogStepError(int stepIndex, string message)
    {
        Debug.LogError($"[SequenceManager] Step {stepIndex}: {message}");
    }

    static string DescribeTargetDto(TargetDto target)
    {
        if (target == null)
        {
            return "null";
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(target.unitId))
        {
            parts.Add($"unitId='{target.unitId}'");
        }

        if (!string.IsNullOrWhiteSpace(target.structureId))
        {
            parts.Add($"structureId='{target.structureId}'");
        }

        if (!string.IsNullOrWhiteSpace(target.markerId))
        {
            parts.Add($"markerId='{target.markerId}'");
        }

        if (!string.IsNullOrWhiteSpace(target.uiTarget))
        {
            parts.Add($"uiTarget='{target.uiTarget}'");
        }

        if (!string.IsNullOrWhiteSpace(target.clickKind))
        {
            parts.Add($"clickKind='{target.clickKind}'");
        }

        parts.Add($"tile=({target.x},{target.y})");
        return string.Join(", ", parts);
    }

    static string FormatSequenceIdList(ICollection<string> ids, int maxCount = 16)
    {
        if (ids == null || ids.Count == 0)
        {
            return "(none)";
        }

        var parts = new List<string>();
        int shown = 0;
        foreach (string id in ids)
        {
            if (shown >= maxCount)
            {
                parts.Add($"... +{ids.Count - maxCount} more");
                break;
            }

            parts.Add(id);
            shown++;
        }

        return string.Join(", ", parts);
    }

    bool TryGetUiSelectable(string key, out Selectable selectable)
    {
        selectable = null;
        if (string.IsNullOrWhiteSpace(key) || uiBindings == null)
        {
            return false;
        }

        for (int i = 0; i < uiBindings.Count; i++)
        {
            UiBindingEntry entry = uiBindings[i];
            if (entry != null && entry.key == key && entry.selectable != null)
            {
                selectable = entry.selectable;
                return true;
            }
        }

        return false;
    }

    bool TryGetUiObject(string key, out GameObject targetObject)
    {
        targetObject = null;
        if (string.IsNullOrWhiteSpace(key) || uiBindings == null)
        {
            return false;
        }

        for (int i = 0; i < uiBindings.Count; i++)
        {
            UiBindingEntry entry = uiBindings[i];
            if (entry != null && entry.key == key)
            {
                if (entry.targetObject != null)
                {
                    targetObject = entry.targetObject;
                    return true;
                }

                if (entry.selectable != null)
                {
                    targetObject = entry.selectable.gameObject;
                    return true;
                }
            }
        }

        return false;
    }

    void SetUiBindingsInteractable(HashSet<string> keys, bool interactable)
    {
        if (keys == null || keys.Count == 0 || uiBindings == null)
        {
            return;
        }

        for (int i = 0; i < uiBindings.Count; i++)
        {
            UiBindingEntry entry = uiBindings[i];
            if (entry == null || entry.selectable == null)
            {
                continue;
            }

            if (keys.Contains(entry.key))
            {
                entry.selectable.interactable = interactable;
            }
        }
    }

    [Serializable]
    public class UiBindingEntry
    {
        public string key;
        public GameObject targetObject;
        public Selectable selectable;
    }
}
