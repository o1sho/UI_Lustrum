using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

public class LustrumMenuController : MonoBehaviour
{
    public enum MenuState { Main, Settings, LoadGame }

    [Header("Camera Movement")]
    [SerializeField] private Camera targetCamera;
    [SerializeField] private float mainMenuY = 0f;
    [SerializeField] private float settingsY = 26.5f;
    [SerializeField] private float loadGameY = -25f;
    [SerializeField] private float cameraSmoothTime = 0.25f;

    [Header("Load Game")]
    [SerializeField] private VisualTreeAsset saveSlotTemplate;
    [SerializeField] private Sprite testSavePreview;
    [SerializeField] private int totalSaveSlots = 10;

    private struct SaveSlotData
    {
        public string Day;
        public string Location;
        public string SaveType;
        public string Date;
        public Sprite Preview;
    }

    private UIDocument _uiDocument;
    private VisualElement _screenMain;
    private VisualElement _screenSettings;
    private VisualElement _screenLoadGame;
    private ScrollView _slotsScroll;

    // Память фокуса для главного меню
    private Button _btnResume;
    private Button _btnSettings;
    private Button _btnLoadGame;
    private Button _lastMainMenuButton;

    // Контролы экрана Settings
    private DropdownField _ddLanguage;
    private Slider _sldTextSpeed;
    private Label _lblTextSpeed;
    private Slider _sldAutoSpeed;
    private Label _lblAutoSpeed;
    private Button _btnSizeNormal;
    private Button _btnSizeLarge;

    // Универсальная модалка подтверждения
    private VisualElement _modalOverlay;
    private Label _modalTitle;
    private Label _modalMessage;
    private Button _btnModalCancel;
    private Button _btnModalConfirm;
    private Action _onModalConfirm;
    private VisualElement _returnFocusTarget;
    private bool _isModalOpen;


    private MenuState _currentState = MenuState.Main;
    private float _targetCameraY;
    private float _velocityY;

    private void Awake()
    {
        _uiDocument = GetComponent<UIDocument>();
        if (targetCamera == null) targetCamera = Camera.main;
    }

    private void OnEnable()
    {
        var root = _uiDocument.rootVisualElement;

        // 1. Находим корневые экраны (подхватит и view-load, и screen-load-game)
        _screenMain = root.Q<VisualElement>("screen-main");
        _screenSettings = root.Q<VisualElement>("screen-settings");
        _screenLoadGame = root.Q<VisualElement>("view-load") ?? root.Q<VisualElement>("screen-load-game");
        _slotsScroll = _screenLoadGame?.Q<ScrollView>("slots-scroll");

        // Генерируем 10 слотов ДО SetupHoverFocus, чтобы на них тоже повесился hover-фокус
        PopulateSaveSlots();

        // 2. Включаем Focus Follows Hover для всех кнопок (включая сгенерированные слоты)
        SetupHoverFocus(root);

        // 5. Модальное окно подтверждения
        _modalOverlay = root.Q<VisualElement>("modal-overlay");
        _modalTitle = _modalOverlay?.Q<Label>("modal-title");
        _modalMessage = _modalOverlay?.Q<Label>("modal-message");
        _btnModalCancel = _modalOverlay?.Q<Button>("btn-modal-cancel");
        _btnModalConfirm = _modalOverlay?.Q<Button>("btn-modal-confirm");

        _btnModalCancel?.RegisterCallback<ClickEvent>(_ => CloseModal());
        _btnModalConfirm?.RegisterCallback<ClickEvent>(_ =>
        {
            var action = _onModalConfirm;
            CloseModal();
            action?.Invoke();
        });

        SetupModalFocusTrap(root);

        // Клик по тёмному фону вокруг карточки тоже закрывает модалку
        _modalOverlay?.RegisterCallback<ClickEvent>(evt =>
        {
            if (evt.target == _modalOverlay)
                CloseModal();
        });

        // Скрываем модалку на старте без анимации
        if (_modalOverlay != null)
        {
            _modalOverlay.AddToClassList("modal-overlay--hidden");
            _modalOverlay.style.display = DisplayStyle.None;
        }

        // 3. Кнопки главного меню
        _btnResume = _screenMain?.Q<Button>("btn-resume");
        _btnSettings = _screenMain?.Q<Button>("btn-settings");
        _btnLoadGame = _screenMain?.Q<Button>("btn-load-game");
        _lastMainMenuButton = _btnResume;

        _btnSettings?.RegisterCallback<ClickEvent>(_ =>
        {
            _lastMainMenuButton = _btnSettings;
            SwitchState(MenuState.Settings);
        });

        _btnLoadGame?.RegisterCallback<ClickEvent>(_ =>
        {
            _lastMainMenuButton = _btnLoadGame;
            SwitchState(MenuState.LoadGame);
        });

        var btnQuit = _screenMain?.Q<Button>("btn-quit");
        btnQuit?.RegisterCallback<ClickEvent>(_ =>
        {
            ShowModal(
                "QUIT GAME?",
                "The game will close and any unsaved progress will be lost.",
                "CANCEL",
                "QUIT",
                () => Debug.Log("Quit confirmed!"),
                btnQuit
            );
        });

        // Кнопки Back в правом нижнем углу (ищем отдельно в каждом экране)
        _screenSettings?.Q<Button>("btn-back-hint")?.RegisterCallback<ClickEvent>(_ => SwitchState(MenuState.Main));
        _screenLoadGame?.Q<Button>("btn-back-hint")?.RegisterCallback<ClickEvent>(_ => SwitchState(MenuState.Main));

        // 4. Вкладки и контролы экрана Settings
        SetupTabs(root);

        _ddLanguage = root.Q<DropdownField>("dd-language");

        _sldTextSpeed = root.Q<Slider>("slider-text-speed");
        _lblTextSpeed = root.Q<Label>("label-text-speed");
        BindSlider(_sldTextSpeed, _lblTextSpeed);

        _sldAutoSpeed = root.Q<Slider>("slider-auto-speed");
        _lblAutoSpeed = root.Q<Label>("label-auto-speed");
        BindSlider(_sldAutoSpeed, _lblAutoSpeed);

        _btnSizeNormal = root.Q<Button>("btn-size-normal");
        _btnSizeLarge = root.Q<Button>("btn-size-large");
        _btnSizeNormal?.RegisterCallback<ClickEvent>(_ => SetTextSize(true));
        _btnSizeLarge?.RegisterCallback<ClickEvent>(_ => SetTextSize(false));

        var btnReset = root.Q<Button>("btn-reset");
        btnReset?.RegisterCallback<ClickEvent>(_ =>
        {
            ShowModal(
                "RESET SETTINGS?",
                "All settings will be reset to their defaults.",
                "CANCEL",
                "RESET",
                ResetSettings,
                btnReset
            );
        });

        root.Q<Button>("btn-apply")?.RegisterCallback<ClickEvent>(_ =>
        {
            Debug.Log($"Applied! Lang: {_ddLanguage?.value}, TextSpeed: {_sldTextSpeed?.value:0.0}");
            SwitchState(MenuState.Main);
        });

        // 5. Стартовое состояние без анимации + фокус на RESUME
        _currentState = MenuState.Main;
        _targetCameraY = mainMenuY;
        SetScreenVisible(_screenMain, true, "screen--hidden-bottom", instant: true);
        SetScreenVisible(_screenSettings, false, "screen--hidden-top", instant: true);
        SetScreenVisible(_screenLoadGame, false, "screen--hidden-bottom", instant: true);
        FocusDelayed(_btnResume);
    }

    private void Update()
    {
        if (targetCamera != null)
        {
            Vector3 pos = targetCamera.transform.position;
            pos.y = Mathf.SmoothDamp(pos.y, _targetCameraY, ref _velocityY, cameraSmoothTime);
            targetCamera.transform.position = pos;
        }

        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            if (_isModalOpen)
            {
                CloseModal();
            }
            else if (_currentState != MenuState.Main)
            {
                SwitchState(MenuState.Main);
            }
        }
    }

    public void SwitchState(MenuState newState)
    {
        if (_currentState == newState) return;
        _currentState = newState;

        switch (newState)
        {
            case MenuState.Main:
                _targetCameraY = mainMenuY;
                SetScreenVisible(_screenMain, true, "screen--hidden-bottom");
                SetScreenVisible(_screenSettings, false, "screen--hidden-top");
                SetScreenVisible(_screenLoadGame, false, "screen--hidden-bottom");
                FocusDelayed(_lastMainMenuButton ?? _btnResume);
                break;

            case MenuState.Settings:
                _targetCameraY = settingsY;
                SetScreenVisible(_screenMain, false, "screen--hidden-bottom");
                SetScreenVisible(_screenSettings, true, "screen--hidden-top");
                SetScreenVisible(_screenLoadGame, false, "screen--hidden-bottom");

                var activeTab = _screenSettings?.Q<Button>(className: "tab-btn--active");
                FocusDelayed(activeTab);
                break;

            case MenuState.LoadGame:
                _targetCameraY = loadGameY;
                SetScreenVisible(_screenMain, false, "screen--hidden-top");
                SetScreenVisible(_screenSettings, false, "screen--hidden-top");
                SetScreenVisible(_screenLoadGame, true, "screen--hidden-bottom");

                if (_slotsScroll != null)
                    _slotsScroll.scrollOffset = Vector2.zero;

                var firstSlot = _slotsScroll?.Q<Button>("save-slot");
                FocusDelayed(firstSlot);
                break;
        }
    }

    private void PopulateSaveSlots()
    {
        if (_slotsScroll == null || saveSlotTemplate == null)
        {
            Debug.LogWarning("Не назначен slots-scroll или saveSlotTemplate!");
            return;
        }

        _slotsScroll.Clear();

        var mockSaves = new SaveSlotData[]
        {
            new SaveSlotData
            {
                Day = "DAY 2",
                Location = "RAILWAY PLATFORM",
                SaveType = "Autosave",
                Date = "5/26/2026, 4:09 PM",
                Preview = testSavePreview
            },
            new SaveSlotData
            {
                Day = "DAY 6",
                Location = "FARMLAND",
                SaveType = "Manual Save",
                Date = "4/12/2026, 1:21 PM",
                Preview = testSavePreview
            }
        };

        for (int i = 0; i < totalSaveSlots; i++)
        {
            var instance = saveSlotTemplate.Instantiate();
            var slotBtn = instance.Q<Button>("save-slot");
            if (slotBtn == null) continue;

            bool hasSave = i < mockSaves.Length;
            int slotIndex = i + 1;
            var titleLabel = slotBtn.Q<Label>("slot-title");

            if (hasSave)
            {
                var data = mockSaves[i];
                slotBtn.RemoveFromClassList("save-slot--empty");

                if (titleLabel != null) titleLabel.text = $"CASE FILE {slotIndex}";

                var dayLabel = slotBtn.Q<Label>("slot-day");
                if (dayLabel != null) dayLabel.text = data.Day;

                var locationLabel = slotBtn.Q<Label>("slot-location");
                if (locationLabel != null) locationLabel.text = data.Location;

                var typeLabel = slotBtn.Q<Label>("slot-type");
                if (typeLabel != null) typeLabel.text = data.SaveType;

                var dateLabel = slotBtn.Q<Label>("slot-date");
                if (dateLabel != null) dateLabel.text = data.Date;

                var preview = slotBtn.Q<VisualElement>("slot-preview");
                if (preview != null && data.Preview != null)
                    preview.style.backgroundImage = new StyleBackground(data.Preview);

                slotBtn.clicked += () =>
                {
                    ShowModal(
                        $"LOAD CASE FILE {slotIndex}?",
                        "Any unsaved progress will be lost.",
                        "CANCEL",
                        "LOAD",
                        () => Debug.Log($"Загружаем CASE FILE {slotIndex}!"),
                        slotBtn
                    );
                };

            }
            else
            {
                slotBtn.AddToClassList("save-slot--empty");

                if (titleLabel != null) titleLabel.text = "EMPTY GAME";

                slotBtn.focusable = false;
            }

            _slotsScroll.Add(slotBtn);
        }
    }

    private void SetupHoverFocus(VisualElement root)
    {
        root.Query<Button>().ForEach(RegisterHoverFocus);
    }

    private void RegisterHoverFocus(VisualElement el)
    {
        if (el == null) return;
        el.RegisterCallback<PointerEnterEvent>(_ =>
        {
            if (el.focusable && el.enabledInHierarchy)
                el.Focus();
        });
    }

    private void FocusDelayed(VisualElement target)
    {
        if (target == null) return;

        target.schedule.Execute(() =>
        {
            if (target.focusable && target.resolvedStyle.display != DisplayStyle.None)
                target.Focus();
        }).StartingIn(30);
    }

    private void SetScreenVisible(VisualElement screen, bool visible, string hiddenClass, bool instant = false)
    {
        if (screen == null) return;

        if (visible)
        {
            screen.RemoveFromClassList("hidden");
            screen.style.display = DisplayStyle.Flex;

            if (instant)
            {
                screen.RemoveFromClassList("screen--hidden-top");
                screen.RemoveFromClassList("screen--hidden-bottom");
            }
            else
            {
                screen.schedule.Execute(() =>
                {
                    screen.RemoveFromClassList("screen--hidden-top");
                    screen.RemoveFromClassList("screen--hidden-bottom");
                }).StartingIn(10);
            }
        }
        else
        {
            screen.AddToClassList(hiddenClass);

            if (instant)
            {
                screen.style.display = DisplayStyle.None;
            }
            else
            {
                screen.schedule.Execute(() =>
                {
                    if (screen.ClassListContains(hiddenClass))
                        screen.style.display = DisplayStyle.None;
                }).StartingIn(360);
            }
        }
    }

    private void SetupTabs(VisualElement root)
    {
        string[] tabs = { "game", "audio", "display", "controls" };

        foreach (string tab in tabs)
        {
            var btn = root.Q<Button>($"tab-btn-{tab}");
            if (btn == null) continue;

            string currentTab = tab;
            btn.RegisterCallback<ClickEvent>(_ =>
            {
                foreach (string t in tabs)
                {
                    root.Q<Button>($"tab-btn-{t}")?.EnableInClassList("tab-btn--active", t == currentTab);
                    root.Q<VisualElement>($"page-{t}")?.EnableInClassList("hidden", t != currentTab);
                }
            });
        }
    }

    private void BindSlider(Slider slider, Label valueLabel, float step = 0.1f)
    {
        if (slider == null || valueLabel == null) return;

        valueLabel.text = slider.value.ToString("0.0", CultureInfo.InvariantCulture);

        slider.RegisterValueChangedCallback(evt =>
        {
            float snapped = Mathf.Round(evt.newValue / step) * step;
            slider.SetValueWithoutNotify(snapped);
            valueLabel.text = snapped.ToString("0.0", CultureInfo.InvariantCulture);
        });
    }

    private void SetTextSize(bool isNormal)
    {
        _btnSizeNormal?.EnableInClassList("seg-btn--active", isNormal);
        _btnSizeLarge?.EnableInClassList("seg-btn--active", !isNormal);
    }

    private void ResetSettings()
    {
        if (_ddLanguage != null) _ddLanguage.index = 0;
        if (_sldTextSpeed != null) _sldTextSpeed.value = 0.5f;
        if (_sldAutoSpeed != null) _sldAutoSpeed.value = 0.5f;
        SetTextSize(true);
    }

    public void ShowModal(string title, string message, string LB, string RB,Action onConfirm, VisualElement returnFocusTarget = null)
    {
        if (_modalOverlay == null) return;

        _isModalOpen = true;
        _onModalConfirm = onConfirm;
        _returnFocusTarget = returnFocusTarget;

        if (_modalTitle != null) _modalTitle.text = title;
        if (_modalMessage != null) _modalMessage.text = message;
        if (_btnModalCancel != null) _btnModalCancel.text = LB;
        if (_btnModalConfirm != null) _btnModalConfirm.text = RB;

        _modalOverlay.style.display = DisplayStyle.Flex;

        // Небольшая задержка 10мс нужна, чтобы браузерный/UI Toolkit рендер успел
        // применить display: Flex до снятия класса — иначе transition не проиграется
        _modalOverlay.schedule.Execute(() =>
        {
            _modalOverlay.RemoveFromClassList("modal-overlay--hidden");
        }).StartingIn(10);

        // По стандарту ПК/консолей для подтверждений фокус ставим на CANCEL (безопасный выбор)
        FocusDelayed(_btnModalCancel);
    }

    public void CloseModal()
    {
        if (!_isModalOpen || _modalOverlay == null) return;

        _isModalOpen = false;
        _onModalConfirm = null;
        _modalOverlay.AddToClassList("modal-overlay--hidden");

        _modalOverlay.schedule.Execute(() =>
        {
            if (!_isModalOpen)
                _modalOverlay.style.display = DisplayStyle.None;
        }).StartingIn(200);

        FocusDelayed(_returnFocusTarget);
        _returnFocusTarget = null;
    }

    private void SetupModalFocusTrap(VisualElement root)
    {
        root.RegisterCallback<NavigationMoveEvent>(evt =>
        {
            if (!_isModalOpen) return;

            var focused = root.focusController?.focusedElement;

            if (focused != _btnModalCancel && focused != _btnModalConfirm)
            {
                // Если фокус вдруг слетел (например, после клика по фону) — возвращаем в модалку
                _btnModalCancel?.Focus();
            }
            else if (evt.direction == NavigationMoveEvent.Direction.Left ||
                    evt.direction == NavigationMoveEvent.Direction.Right ||
                    evt.direction == NavigationMoveEvent.Direction.Next ||
                    evt.direction == NavigationMoveEvent.Direction.Previous)
            {
                var next = focused == _btnModalCancel ? _btnModalConfirm : _btnModalCancel;
                next?.Focus();
            }

            // Останавливаем стандартную навигацию (включая Up / Down), чтобы фокус не ушёл на фон
            evt.StopPropagation();
        }, TrickleDown.TrickleDown);
    }

}

