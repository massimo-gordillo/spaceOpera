using System;
using UnityEngine;
using System.Collections;
using UnityEngine.UI;
using TMPro;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;

using System.IO;

//using UnityEngine.Networking;

namespace SlimUI.ModernMenu{
	public class UIMenuManager : MonoBehaviour {
		private Animator CameraObject;
        public AudioSource introAudio;
        private InputAction continueAction;
		public GameValuesSO gameValuesSO;
		public bool isGameValuesLoaded = false;
        public static bool isAnimating = true;
        //public GameMaster gameMaster;// = new GameMaster();

        // campaign button sub menu
        [Header("MENUS")]
        [Tooltip("The Menu for when the MAIN menu buttons")]
        public GameObject mainMenu;
        [Tooltip("The first list of buttons")]
        public GameObject firstMenu;
        [Tooltip("The Menu for when the PLAY button is clicked")]
        public GameObject playMenu;
        [Tooltip("The Menu for when the EXIT button is clicked")]
        public GameObject exitMenu;
        [Tooltip("Optional 4th Menu")]
        public GameObject extrasMenu;

        public enum Theme {custom1, custom2, custom3};
        [Header("THEME SETTINGS")]
        public Theme theme;
        //private int themeIndex;
        public ThemedUIData themeController;

        [Header("PANELS")]
        [Tooltip("The UI Panel parenting all sub menus")]
        public GameObject mainCanvas;
        [Tooltip("The UI Panel that holds the CONTROLS window tab")]
        public GameObject PanelControls;
        [Tooltip("The UI Panel that holds the VIDEO window tab")]
        public GameObject PanelVideo;
        [Tooltip("The UI Panel that holds the GAME window tab")]
        public GameObject PanelGame;
        [Tooltip("The UI Panel that holds the KEY BINDINGS window tab")]
        public GameObject PanelKeyBindings;
        [Tooltip("The UI Sub-Panel under KEY BINDINGS for MOVEMENT")]
        public GameObject PanelMovement;
        [Tooltip("The UI Sub-Panel under KEY BINDINGS for COMBAT")]
        public GameObject PanelCombat;
        [Tooltip("The UI Sub-Panel under KEY BINDINGS for GENERAL")]
        public GameObject PanelGeneral;
        public GameObject PanelSelect;
        

        // highlights in settings screen
        [Header("SETTINGS SCREEN")]
        [Tooltip("Highlight Image for when GAME Tab is selected in Settings")]
        public GameObject lineGame;
        [Tooltip("Highlight Image for when VIDEO Tab is selected in Settings")]
        public GameObject lineVideo;
        [Tooltip("Highlight Image for when CONTROLS Tab is selected in Settings")]
        public GameObject lineControls;
        [Tooltip("Highlight Image for when KEY BINDINGS Tab is selected in Settings")]
        public GameObject lineKeyBindings;
        [Tooltip("Highlight Image for when MOVEMENT Sub-Tab is selected in KEY BINDINGS")]
        public GameObject lineMovement;
        [Tooltip("Highlight Image for when COMBAT Sub-Tab is selected in KEY BINDINGS")]
        public GameObject lineCombat;
        [Tooltip("Highlight Image for when GENERAL Sub-Tab is selected in KEY BINDINGS")]
        public GameObject lineGeneral;

        [Header("LOADING SCREEN")]
		[Tooltip("If this is true, the loaded scene won't load until receiving user input")]
		public bool waitForInput = true;
        public GameObject loadingMenu;
		[Tooltip("The loading bar Slider UI element in the Loading Screen")]
        public Slider loadingBar;
        public TMP_Text loadPromptText;
		//public KeyCode userPromptKey;

		[Header("SFX")]
        [Tooltip("The GameObject holding the Audio Source component for the HOVER SOUND")]
        public AudioSource hoverSound;
        [Tooltip("The GameObject holding the Audio Source component for the AUDIO SLIDER")]
        public AudioSource sliderSound;
        [Tooltip("The GameObject holding the Audio Source component for the SWOOSH SOUND when switching to the Settings Screen")]
        public AudioSource swooshSound;

        public AsyncOperation sceneLoadingOperation = null;
        public Button startGameButton;
        public TMP_Text startGameButtonText;

        public GameObject progenySelectMenu;
        public TutorialManager tutorialManager;

        [Tooltip("scenarioId from tutorial_curriculum_manifest.json (tracks or extraScenarios).")]
        public string playableTutorialScenarioId = "tutorial_universal_intro";

        [Header("Tutorial curriculum grid")]
        [Tooltip("Canv_Main / TUTORIAL panel. Lesson buttons under this root are refreshed for lock/checkmark.")]
        public GameObject tutorialCurriculumRoot;
        [Tooltip("Scene-authored lesson buttons (each has scenarioId set in Inspector). If empty, buttons are found under tutorialCurriculumRoot.")]
        public TutorialLessonButton[] tutorialLessonButtons;

        void Awake()
        {


            // Create the Input Action from the "UI" Action Map
            var actionMap = new InputActionMap("UI");

            // Define the "Continue" action and bind it to a key (e.g., Spacebar)
            continueAction = actionMap.AddAction("Continue", binding: "<Keyboard>/anyKey");

            // Enable the action map
            actionMap.Enable();

            //StartCoroutine(CheckStreamingAssets());
            startGameButton.interactable=false;
            startGameButtonText.text = "Loading...";

        }

        /*IEnumerator CheckStreamingAssets()
        {
            string filePath = Path.Combine(Application.streamingAssetsPath, "UnitValues.json");
            Debug.Log("Checking file at: " + filePath);

            using (UnityWebRequest www = UnityWebRequest.Get(filePath))
            {
                yield return www.SendWebRequest();
                if (www.result == UnityWebRequest.Result.Success)
                {
                    Debug.Log("File successfully loaded: " + www.downloadHandler.text);
                }
                else
                {
                    Debug.LogError("ASSETS: File NOT found in StreamingAssets!");
                }
            }
        }
            *//*            if (File.Exists(filePath))
                        {
                            Debug.Log("ASSETS: File exists in StreamingAssets!");
                        }
                        else
                        {
                            Debug.LogError("ASSETS: File NOT found in StreamingAssets!");
                        }*//*
        //}*/

        void OnEnable()
        {
            continueAction.Enable();
        }

        void OnDisable()
        {
            continueAction.Disable();
        }


        void Start(){
			CameraObject = transform.GetComponent<Animator>();
            //keep initial cameraManager still

            playMenu.SetActive(false);
			exitMenu.SetActive(false);
			if(extrasMenu) extrasMenu.SetActive(false);
			DisableTutorialCurriculumMenu();
			firstMenu.SetActive(true);
			mainMenu.SetActive(true);

            if (!isAnimating)
            {
                muteMusic(0.25f);
            }

			SetThemeColors();

            if (MatchSettings.openTutorialMenuOnLoad)
            {
                MatchSettings.openTutorialMenuOnLoad = false;
                OpenTutorialCurriculumMenu();
            }
		}

/*        void Update()
        {

            bool keyPressed = Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame;
            bool touchPressed = Touchscreen.current != null && Touchscreen.current.primaryTouch.press.isPressed;


            if (keyPressed || touchPressed)

            {
                Debug.Log("Key pressed, loading next scene...");
            }
        }*/

        void SetThemeColors()
		{
			switch (theme)
			{
				case Theme.custom1:
					themeController.currentColor = themeController.custom1.graphic1;
					themeController.textColor = themeController.custom1.text1;
					//themeIndex = 0;
					break;
				case Theme.custom2:
					themeController.currentColor = themeController.custom2.graphic2;
					themeController.textColor = themeController.custom2.text2;
					//themeIndex = 1;
					break;
				case Theme.custom3:
					themeController.currentColor = themeController.custom3.graphic3;
					themeController.textColor = themeController.custom3.text3;
					//themeIndex = 2;
					break;
				default:
					Debug.Log("Invalid theme selected.");
					break;
			}
		}

		public void PlayCampaign(){
			exitMenu.SetActive(false);
			if(extrasMenu) extrasMenu.SetActive(false);
			DisableTutorialCurriculumMenu();
			playMenu.SetActive(true);
		}
		
		public void PlayCampaignMobile(){
			exitMenu.SetActive(false);
			if(extrasMenu) extrasMenu.SetActive(false);
			DisableTutorialCurriculumMenu();
			playMenu.SetActive(true);
			mainMenu.SetActive(false);
		}

		public void ReturnMenu(){
			playMenu.SetActive(false);
			if(extrasMenu) extrasMenu.SetActive(false);
			exitMenu.SetActive(false);
			DisableTutorialCurriculumMenu();
			mainMenu.SetActive(true);
		}

		public void LoadScene(string scene){
			if(scene != ""){
				StartCoroutine(LoadAsynchronously(scene));
			}
		}

		public void  DisablePlayCampaign(){
			playMenu.SetActive(false);
		}

		/// <summary>Hides the tutorial lesson grid (same role as DisablePlayCampaign for the play submenu).</summary>
		public void DisableTutorialCurriculumMenu()
		{
			if (tutorialCurriculumRoot != null)
			{
				tutorialCurriculumRoot.SetActive(false);
			}
		}

		public void Position2(){
			DisablePlayCampaign();
			DisableTutorialCurriculumMenu();
            
            CameraObject.SetFloat("Animate",1);
        }
        


		public void Position1(){
			DisablePlayCampaign();
			DisableTutorialCurriculumMenu();
            
            CameraObject.SetFloat("Animate",0);
        }

        public void Position3()
        {
            DisablePlayCampaign();
			DisableTutorialCurriculumMenu();
            CameraObject.SetFloat("Animate", 2);
        }

        public void Position4()
        {
            DisablePlayCampaign();
			DisableTutorialCurriculumMenu();
            tutorialManager.FadeIn(true);
            CameraObject.SetFloat("Animate", 3);
        }

        /// <summary>
        /// Opens the curriculum lesson grid without the slideshow TutorialManager.
        /// Wire Btn_Tutorial_Dynamic On Click here. Also used when returning from GameScene.
        /// </summary>
        public void OpenTutorialCurriculumMenu()
        {
            exitMenu.SetActive(false);
            if (extrasMenu) extrasMenu.SetActive(false);
            DisablePlayCampaign();

            if (tutorialManager != null)
            {
                tutorialManager.FadeIn(false);
            }

            //CameraObject.SetFloat("Animate", 3);

            if (tutorialCurriculumRoot != null)
            {
                tutorialCurriculumRoot.SetActive(true);
            }

            RefreshTutorialCurriculumGrid();
        }

        public void RefreshTutorialCurriculumGrid()
        {
            TutorialLessonButton[] buttons = tutorialLessonButtons;
            if (buttons == null || buttons.Length == 0)
            {
                if (tutorialCurriculumRoot != null)
                {
                    buttons = tutorialCurriculumRoot.GetComponentsInChildren<TutorialLessonButton>(true);
                }
            }

            if (buttons == null || buttons.Length == 0)
            {
                Debug.LogWarning("[UIMenuManager] No TutorialLessonButton components found. Place buttons under TUTORIAL and set each scenarioId in the Inspector.");
                return;
            }

            for (int i = 0; i < buttons.Length; i++)
            {
                if (buttons[i] != null)
                {
                    buttons[i].RefreshVisualState();
                }
            }
        }

        /*        public void Position0()
                {
                    DisablePlayCampaign();
                    CameraObject.SetFloat("Animate", 10);
                }*/

        void DisablePanels(){
			PanelControls.SetActive(false);
			PanelVideo.SetActive(false);
			PanelGame.SetActive(false);
			PanelKeyBindings.SetActive(false);

			lineGame.SetActive(false);
			lineControls.SetActive(false);
			lineVideo.SetActive(false);
			lineKeyBindings.SetActive(false);

			PanelMovement.SetActive(false);
			lineMovement.SetActive(false);
			PanelCombat.SetActive(false);
			lineCombat.SetActive(false);
			PanelGeneral.SetActive(false);
			lineGeneral.SetActive(false);
		}

		public void GamePanel(){
			DisablePanels();
			PanelGame.SetActive(true);
			lineGame.SetActive(true);
		}

		public void VideoPanel(){
			DisablePanels();
			PanelVideo.SetActive(true);
			lineVideo.SetActive(true);
		}

		public void ControlsPanel(){
			DisablePanels();
			PanelControls.SetActive(true);
			lineControls.SetActive(true);
		}

		public void KeyBindingsPanel(){
			DisablePanels();
			MovementPanel();
			PanelKeyBindings.SetActive(true);
			lineKeyBindings.SetActive(true);
		}

		public void MovementPanel(){
			DisablePanels();
			PanelKeyBindings.SetActive(true);
			PanelMovement.SetActive(true);
			lineMovement.SetActive(true);
		}

		public void CombatPanel(){
			DisablePanels();
			PanelKeyBindings.SetActive(true);
			PanelCombat.SetActive(true);
			lineCombat.SetActive(true);
		}

		public void GeneralPanel(){
			DisablePanels();
			PanelKeyBindings.SetActive(true);
			PanelGeneral.SetActive(true);
			lineGeneral.SetActive(true);
		}

		public void PlayHover(){
			hoverSound.Play();
		}

		public void PlaySFXHover(){
			sliderSound.Play();
		}

		public void PlaySwoosh(){
			//swooshSound.Play();
		}

		// Are You Sure - Quit Panel Pop Up
		public void AreYouSure(){
			exitMenu.SetActive(true);
			if(extrasMenu) extrasMenu.SetActive(false);
			DisablePlayCampaign();
			DisableTutorialCurriculumMenu();
		}

		public void AreYouSureMobile(){
			exitMenu.SetActive(true);
			if(extrasMenu) extrasMenu.SetActive(false);
			mainMenu.SetActive(false);
			DisablePlayCampaign();
			DisableTutorialCurriculumMenu();
		}

		public void ExtrasMenu(){
			playMenu.SetActive(false);
			DisableTutorialCurriculumMenu();
			if(extrasMenu) extrasMenu.SetActive(true);
			exitMenu.SetActive(false);
		}

		public void QuitGame(){
			#if UNITY_EDITOR
				UnityEditor.EditorApplication.isPlaying = false;
			#else
				Application.Quit();
			#endif
		}

        //write me a loadasynchronously function which waits for both the scene and the game values to load.    



        // Main coroutine that handles loading both game values and the scene
        IEnumerator LoadAsynchronously(string sceneName)
        {
            // Activate loading screen UI right away
            mainCanvas.SetActive(false);
            PanelSelect.SetActive(false);
            loadingMenu.SetActive(true);
			loadPromptText.text = "Loading...";
            StartCoroutine(muteMusic(1.3f));

            // Start the game values loading coroutine (no need to store the coroutine in an AsyncOperation)
            StartCoroutine(LoadGameValuesAsync());

            // Start loading the scene asynchronously
            sceneLoadingOperation = SceneManager.LoadSceneAsync(sceneName);
            sceneLoadingOperation.allowSceneActivation = false;
            // While both operations are in progress, update the loading screen
            while (!sceneLoadingOperation.isDone)
            {
                // Update the loading bar based on the scene loading progress
                float progress = Mathf.Clamp01(sceneLoadingOperation.progress / .95f);
                //loadingBar.value = progress;

                // Check if scene is nearly loaded and wait for user input to continue
                if (sceneLoadingOperation.progress >= 0.9f && isGameValuesLoaded)
                {
                    loadPromptText.text = "Ready...";
                    loadingBar.value = 1;

                    startGameButton.interactable = true;
                    startGameButtonText.text = "Play";
                    // Wait for input before activating the scene
                    if (continueAction.WasPressedThisFrame())
                    {
                        setSceneLoadOperationTrue();
                    }
                }

                yield return null;
            }
        }

        IEnumerator muteMusic(float duration)
        {
            float startVolume = introAudio.volume;
            float elapsedTime = 0f;

            while (elapsedTime < duration)
            {
                elapsedTime += Time.deltaTime;
                float t = Mathf.Clamp01(elapsedTime / duration);

                // Ease-out cubic: y = 1 - (1 - t)^3
                float easedT = 1f - Mathf.Pow(1f - t, 3f);

                introAudio.volume = Mathf.Lerp(startVolume, 0f, easedT);
                yield return null;
            }

            introAudio.volume = 0f;
        }



        public void setSceneLoadOperationTrue()
        {
            if (sceneLoadingOperation != null)
            {
                startGameButtonText.text = "Play";
                sceneLoadingOperation.allowSceneActivation = true;
            }
            else
                Debug.LogError("Scene Loading Operation is null");
        }

        // Game Values async loader
        IEnumerator LoadGameValuesAsync()
        {
			
            // Start initializing game values and show a loading message
            Debug.Log("Initializing Game Values...");
			yield return null;
			loadingBar.value = 0.05f;

            // Update the prompt for the next loading step
            loadPromptText.text = "Loading... Modifying Tiles";
            yield return new WaitForSeconds(0.5f); // Simulate loading time for tile data
            gameValuesSO.LoadTilesFromCSV();
            loadingBar.value = 0.3f; // Update the loading bar for tiles

            // Update the prompt for combat multipliers
            loadPromptText.text = "Loading... Setting Combat Multipliers";
            yield return new WaitForSeconds(0.5f); // Simulate loading time for combat multipliers
            gameValuesSO.LoadCombatMultipliersFromCSV();
            loadingBar.value = 0.4f; // Update the loading bar for combat multipliers

            loadPromptText.text = "Loading... Modifying Unit Prefabs";
            yield return null;
            // Load Unit data from CSV (simulate with WaitForSeconds if necessary)
            //yield return new WaitForSeconds(0.1f); // Simulate loading time for unit data
            gameValuesSO.LoadUnitsFromCSV();
            loadingBar.value = 0.9f; // Update the loading bar as units are loaded

            // Finalize loading and set loading prompt to complete
            loadPromptText.text = "Loading... Game Scene";
            loadingBar.value = 1.0f; // Final loading bar state
            yield return new WaitForSeconds(0.1f); // Simulate a final pause before game values are fully initialized

            // Flag to check if user can continue to the next scene
            Debug.Log("Game Values Loaded");
            isGameValuesLoaded = true;

			// Optionally, you can initialize or set up any other game values here
			// gameValues.initialize(); // Uncomment to initialize your game values

			// Return from this coroutine after all tasks are done
			gameValuesSO.isInit = true;
            yield return null;
        }

        public void StartPlayableTutorialFromMenu()
        {
            string scenarioId = string.IsNullOrWhiteSpace(playableTutorialScenarioId)
                ? SequenceCurriculum.GetFirstIncompleteScenarioId()
                : playableTutorialScenarioId;
            StartTutorialScenarioFromMenu(scenarioId);
        }

        /// <summary>Wire tutorial list buttons: pass scenarioId from tutorial_curriculum_manifest.json.</summary>
        public void StartTutorialScenarioFromMenu(string scenarioId)
        {
            if (string.IsNullOrWhiteSpace(scenarioId))
            {
                return;
            }

            if (!SequenceCurriculum.IsUnlocked(scenarioId))
            {
                Debug.LogWarning($"[UIMenuManager] Tutorial '{scenarioId}' is locked.");
                return;
            }

            if (!MatchSettings.ApplyScenarioPayload(scenarioId.Trim()))
            {
                return;
            }

            LoadScene("GameScene");
        }

    }


}