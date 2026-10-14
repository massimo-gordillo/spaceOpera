using UnityEngine;
using UnityEngine.UI;
using SlimUI.ModernMenu;

/// <summary>
/// Scene-authored curriculum lesson button. Set <see cref="scenarioId"/> and label text in the Inspector.
/// Wire Button On Click → <see cref="OnClicked"/>. Lock/checkmark refresh from PlayerPrefs on menu open.
/// </summary>
public class TutorialLessonButton : MonoBehaviour
{
    [Tooltip("scenarioId from tutorial_curriculum_manifest.json tracks.")]
    [SerializeField]
    string scenarioId;

    [SerializeField] Button button;
    [SerializeField] GameObject checkmark;
    [SerializeField] CanvasGroup canvasGroup;
    [Tooltip("Optional. If unset, UIMenuManager is found in the menu scene at runtime.")]
    [SerializeField]
    UIMenuManager menuManager;

    public string ScenarioId => scenarioId;

    void Awake()
    {
        if (button == null)
        {
            button = GetComponent<Button>();
        }

        if (canvasGroup == null)
        {
            canvasGroup = GetComponent<CanvasGroup>();
        }

        if (menuManager == null)
        {
            menuManager = FindObjectOfType<UIMenuManager>();
        }
    }

    /// <summary>Wire Button On Click in the Inspector.</summary>
    public void OnClicked()
    {
        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            Debug.LogWarning($"[TutorialLessonButton] '{name}' has no scenarioId.", this);
            return;
        }

        if (menuManager == null)
        {
            menuManager = FindObjectOfType<UIMenuManager>();
        }

        if (menuManager == null)
        {
            Debug.LogError("[TutorialLessonButton] UIMenuManager not found.", this);
            return;
        }

        menuManager.StartTutorialScenarioFromMenu(scenarioId.Trim());
    }

    /// <summary>Updates lock + checkmark from saved progress. Does not change label text.</summary>
    public void RefreshVisualState()
    {
        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            if (button != null)
            {
                button.interactable = false;
            }

            if (checkmark != null)
            {
                checkmark.SetActive(false);
            }

            return;
        }

        string id = scenarioId.Trim();
        bool unlocked = SequenceCurriculum.IsUnlocked(id);
        bool completed = SequenceCurriculum.IsCompleted(id);

        if (checkmark != null)
        {
            checkmark.SetActive(completed);
        }

        if (button != null)
        {
            button.interactable = unlocked;
        }

        if (canvasGroup != null)
        {
            canvasGroup.alpha = unlocked ? 1f : 0.45f;
            canvasGroup.blocksRaycasts = unlocked;
            canvasGroup.interactable = unlocked;
        }
    }
}
