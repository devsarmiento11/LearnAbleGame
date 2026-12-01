using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Shared teacher library, folder and archive controller. Existing artwork is reused.
public sealed class TeacherModuleScene : MonoBehaviour
{
    public Sprite viewIcon, editIcon, archiveIcon, deleteIcon;
    public TeacherFolderPopup folderPopup;
    public TMP_Text uploadStatus;
    public Button createFolderButton, uploadModuleButton, backButton, settingsButton;
    public GameObject folderEntryPrefab;
    TeacherModuleStore store;
    TeacherPdfPicker picker;
    readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    readonly List<GameObject> generated = new List<GameObject>();
    List<TeacherModuleFolder> folders = new List<TeacherModuleFolder>();
    List<TeacherPdfModule> modules = new List<TeacherPdfModule>();
    [SerializeField] TMP_InputField title, folderName;
    TMP_InputField search, editTitle;
    [SerializeField] TMP_Dropdown folderOptions, grade;
    TMP_Dropdown filter, editFolder, editGrade, createQuarter, createSubject, sortQuarter, sortSubject;
    TMP_Text status, fileName;
    TMP_InputField linkModule;
    [SerializeField] TMP_Text percent;
    [SerializeField] Slider progress;
    GameObject createPopup, editPopup, archivePopup, deleteFolderPopup, template;
    [SerializeField] ScrollRect scroll;
    [SerializeField] RectTransform content;
    Vector2[] folderPositions;
    float[] folderBottomExtents;
    float folderBlockHeight, folderPadding;
    TeacherPdfModule selected;
    string replacement, currentFolder;
    bool uploadScene, archiveScene, busy;
    GameObject modalBlocker;
    float statusFontSize;
    Task uploadInitialization;
    GameObject uploadPopup;
    [SerializeField] TMP_Text popupStatus;
    string uploadPrompt;
    TMP_Text popupPercent;

    T At<T>(string path) where T : Component
    {
        var found = transform.Find(path);
        if (found == null || !found.TryGetComponent<T>(out var result))
            throw new InvalidOperationException("Missing scene control: " + path);
        return result;
    }
    GameObject Obj(string path) => At<Transform>(path).gameObject;
    void Bind(string path, UnityAction action)
    {
        Bind(At<Button>(path), action);
    }
    void Bind(Button button, UnityAction action)
    {
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(() => { if (!busy) action(); });
    }
    Button UploadButton(Button assigned, string currentName, string previousName)
    {
        if (assigned != null) return assigned;
        var found = transform.Find("Buttons/" + currentName) ?? transform.Find("Buttons/" + previousName);
        if (found != null && found.TryGetComponent<Button>(out var button)) return button;
        throw new InvalidOperationException("Assign the " + currentName + " button in the UploadModuleScene controller.");
    }
    void Run(Func<Task> operation) { if (!busy) Execute(operation); }
    async void Execute(Func<Task> operation)
    {
        busy = true; SetInteractive(false);
        try { await operation(); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (this != null)
            {
                var root = error.GetBaseException();
                string errorMessage = root is Firebase.Firestore.FirestoreException firestore && firestore.ErrorCode == Firebase.Firestore.FirestoreError.PermissionDenied
                    ? "Folder access is blocked by Firebase rules. The teacher-library rules must be published."
                    : root is InvalidOperationException ? root.Message : "Unable to complete this action. Check your connection and Firebase module permissions, then try again.";
                Message(errorMessage);
                if (editPopup != null && editPopup.activeSelf && fileName != null)
                {
                    fileName.enableAutoSizing = true; fileName.fontSizeMin = 10;
                    fileName.text = errorMessage;
                }
                Debug.LogWarning("Teacher modules: " + root.Message);
            }
        }
        finally { if (this != null) { busy = false; SetInteractive(true); } }
    }
    void SetInteractive(bool enabled)
    {
        foreach (var control in GetComponentsInChildren<Selectable>(true)) control.interactable = enabled;
        if (progress != null) progress.interactable = false;
        if (uploadScene && folderOptions != null) folderOptions.interactable = enabled && folders.Count > 0;
    }
    void Message(string message)
    {
        if (folderPopup != null && folderPopup.gameObject.activeSelf)
            folderPopup.ShowMessage(message);
        if (uploadPopup != null && uploadPopup.activeSelf && popupStatus != null)
        {
            popupStatus.richText = false;
            popupStatus.text = message;
            return;
        }
        if (status != null)
        {
            if (statusFontSize <= 0) statusFontSize = status.fontSize;
            status.richText = false; status.text = message;
            status.enableAutoSizing = true; status.fontSizeMin = 10; status.fontSizeMax = statusFontSize;
        }
    }
    void Navigate(string scene)
    {
        if (scroll != null)
            SceneReturnHistory.Save(this, (position: scroll.verticalNormalizedPosition,
                query: uploadScene ? sortSubject.value.ToString() : search != null ? search.text : string.Empty, grade: uploadScene ? sortQuarter.value : filter != null ? filter.value : 0));
        if (scene == "SettingsScene") PlayerPrefs.SetString("SettingsPreviousScene", SceneManager.GetActiveScene().name);
        SceneManager.LoadScene(scene);
    }
    void Awake()
    {
        // A disabled controller must not start network work in the UI-only scene.
        if (!enabled) return;
        uploadScene = SceneManager.GetActiveScene().name == "UploadModuleScene";
        picker = new GameObject("TeacherModulePdfPicker").AddComponent<TeacherPdfPicker>();
        picker.transform.SetParent(transform, false);
        try
        {
            archiveScene = SceneManager.GetActiveScene().name == "ArchiveScene";
            if (uploadScene) SetupUpload(); else if (archiveScene) SetupArchive(); else SetupFolder();
            if (uploadScene)
            {
                RefreshFolders(); SetInteractive(true);
                uploadInitialization = InitializeUpload();
                ObserveUploadInitialization();
                return;
            }
            Run(async () =>
            {
                Message("Loading folders...");
                var dependencies = await ReadWithTimeout(Firebase.FirebaseApp.CheckAndFixDependenciesAsync());
                lifetime.Token.ThrowIfCancellationRequested();
                if (dependencies != Firebase.DependencyStatus.Available) throw new InvalidOperationException("Firebase is unavailable on this device.");
                store = await ReadWithTimeout(TeacherModuleStore.OpenAsync(lifetime.Token));
                folders = await ReadWithTimeout(store.Folders());
                lifetime.Token.ThrowIfCancellationRequested();
                if (uploadScene) { RefreshFolders(); Message(folders.Count == 0 ? "Create a folder to begin." : "Select Module"); }
                else
                {
                    currentFolder = TeacherModuleStore.SelectedFolderId;
                    if (!folders.Any(f => f.Id == currentFolder && f.Owner == TeacherModuleStore.SelectedOwner))
                    { Navigate("UploadModuleScene"); return; }
                    folders = folders.Where(f => f.Owner == TeacherModuleStore.SelectedOwner).ToList();
                    if (!archiveScene) UpdateQuarterIndicator(folders.First(f => f.Id == currentFolder));
                    await ReloadModules();
                }
            });
        }
        catch (Exception error) { Debug.LogError(error); Message(error.Message); }
    }

    async Task InitializeUpload()
    {
        Message("Loading folders...");
        var dependencies = await ReadWithTimeout(Firebase.FirebaseApp.CheckAndFixDependenciesAsync());
        if (dependencies != Firebase.DependencyStatus.Available) throw new InvalidOperationException("Firebase is unavailable on this device.");
        store = await ReadWithTimeout(TeacherModuleStore.OpenAsync(lifetime.Token));
        folders = await ReadWithTimeout(store.Folders());
        lifetime.Token.ThrowIfCancellationRequested();
        RefreshFolders();
        if (!busy) { SetInteractive(true); Message(folders.Count == 0 ? "Create a folder to begin." : "Open a folder to add or manage modules."); }
    }

    async void ObserveUploadInitialization()
    {
        try { await uploadInitialization; }
        catch (Exception error)
        {
            if (this == null || busy) return;
            var root = error.GetBaseException();
            Message(root is Firebase.Firestore.FirestoreException firestore && firestore.ErrorCode == Firebase.Firestore.FirestoreError.PermissionDenied
                ? "Folder access is blocked by Firebase rules. Ask the administrator to check teacher permissions."
                : root is InvalidOperationException ? root.Message : "Unable to load folders. Check your connection and try Create Folder again.");
            Debug.LogWarning("Teacher folders: " + error.GetBaseException().Message);
        }
    }

    async Task<T> ReadWithTimeout<T>(Task<T> read)
    {
        var timeout = Task.Delay(15000, lifetime.Token);
        if (await Task.WhenAny(read, timeout) != read)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            // Observe a late failure without allowing the abandoned read to update UI.
            _ = read.ContinueWith(t => { var observed = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            throw new InvalidOperationException("Connection timed out. Check your internet and try again.");
        }
        lifetime.Token.ThrowIfCancellationRequested();
        return await read;
    }

    public void OpenCreateFolder()
    {
        if (!busy) folderPopup.Show();
    }

    public void ConfirmCreateFolder() => Run(CreateFolderFromPopup);
    public void CancelCreateFolder() { if (!busy) createPopup.SetActive(false); }

    async Task CreateFolderFromPopup()
    {
        string name = TeacherModuleStore.ValidName(folderName.text);
        folderPopup.ShowMessage("Saving folder...");
        if (uploadInitialization != null)
        {
            try { await uploadInitialization; }
            catch { /* Retry account initialization below; never keep controls locked. */ }
        }
        lifetime.Token.ThrowIfCancellationRequested();
        if (store == null) store = await ReadWithTimeout(TeacherModuleStore.OpenAsync(lifetime.Token));
        int quarter = createQuarter.value + 1;
        string subject = createSubject.options[createSubject.value].text;
        string id = await store.CreateFolder(name, quarter, subject);
        lifetime.Token.ThrowIfCancellationRequested();
        folders.RemoveAll(f => f.Id == id && f.Owner == store.Owner);
        folders.Add(new TeacherModuleFolder { Id = id, Name = name, Owner = store.Owner, Quarter = quarter, Subject = subject });
        folders = folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        createPopup.SetActive(false); folderName.text = "";
        sortQuarter.SetValueWithoutNotify(quarter - 1); sortQuarter.RefreshShownValue();
        sortSubject.SetValueWithoutNotify(createSubject.value); sortSubject.RefreshShownValue();
        RefreshFolders(id); Message("Folder created. Open it to add modules.");
    }

    void SetupUpload()
    {
        // This scene is now a folder browser; uploading lives in FolderScene.
        status = uploadStatus;
        createPopup = folderPopup != null ? folderPopup.gameObject : Obj("ConfirmationPopup"); createPopup.SetActive(false);
        if (folderName == null) folderName = At<TMP_InputField>("ConfirmationPopup/InputField (TMP) (1)"); folderName.characterLimit = 100;
        if (folderPopup == null) folderPopup = createPopup.GetComponent<TeacherFolderPopup>();
        if (folderPopup == null) folderPopup = createPopup.AddComponent<TeacherFolderPopup>();
        folderPopup.nameInput = folderName;
        createQuarter = At<TMP_Dropdown>("ConfirmationPopup/QuarterDropdown");
        createSubject = At<TMP_Dropdown>("ConfirmationPopup/SubjectDropdown");
        sortQuarter = At<TMP_Dropdown>("Sorting/QuarterDropdownSort");
        sortSubject = At<TMP_Dropdown>("Sorting/SubjectDropdownSort");
        var savedFilters = SceneReturnHistory.Restore(this, (position: 1f, query: "0", grade: 0));
        sortQuarter.SetValueWithoutNotify(savedFilters.grade); sortQuarter.RefreshShownValue();
        sortSubject.SetValueWithoutNotify(int.TryParse(savedFilters.query, out int subjectIndex) ? subjectIndex : 0); sortSubject.RefreshShownValue();
        sortQuarter.onValueChanged.AddListener(_ => { if (!busy) RefreshFolders(); });
        sortSubject.onValueChanged.AddListener(_ => { if (!busy) RefreshFolders(); });
        folderPopup.confirmButton = At<Button>("ConfirmationPopup/Button (1)");
        folderPopup.cancelButton = At<Button>("ConfirmationPopup/Button");
        createFolderButton = UploadButton(createFolderButton, "CreateFolderBtn", "Button");
        backButton = UploadButton(backButton, "BackBtn", "Button (2)");
        settingsButton = UploadButton(settingsButton, "Settings", "Button (3)");
        Bind(createFolderButton, OpenCreateFolder);
        Bind("ConfirmationPopup/Button", CancelCreateFolder);
        Bind("ConfirmationPopup/Button (1)", ConfirmCreateFolder);
        Bind(backButton, () => SceneReturnHistory.GoBack("MainMenuTeacher"));
        Bind(settingsButton, () => Navigate("SettingsScene"));
        if (scroll == null) scroll = At<ScrollRect>("FoldersScrollView");
        Canvas.ForceUpdateCanvases();
        var viewport = At<RectTransform>("FoldersScrollView/Viewport");
        var originals = At<Transform>("FoldersScrollView/Folders").Cast<Transform>()
            .OrderByDescending(t => Mathf.Round(viewport.InverseTransformPoint(t.position).y * 10))
            .ThenBy(t => viewport.InverseTransformPoint(t.position).x).ToArray();
        folderPositions = originals.Select(t => (Vector2)viewport.InverseTransformPoint(t.position) - new Vector2(viewport.rect.xMin, viewport.rect.yMax)).ToArray();
        folderBottomExtents = originals.Select(t =>
            viewport.InverseTransformPoint(t.position).y - RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, t).min.y).ToArray();
        var rowTops = folderPositions.Select(p => p.y).OrderByDescending(y => y)
            .Aggregate(new List<float>(), (rows, y) => { if (rows.Count == 0 || Mathf.Abs(rows.Last() - y) > .1f) rows.Add(y); return rows; });
        float rowStride = rowTops.Count > 1 ? rowTops[0] - rowTops[1]
            : RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, originals[0]).size.y;
        folderBlockHeight = rowTops[0] - rowTops.Last() + rowStride;
        folderPadding = Mathf.Max(0, viewport.rect.yMax - RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, originals[0]).max.y);
        // Clone the authored folder so its dimensions and label match the current scene.
        template = originals[0].gameObject;
        foreach (var item in originals) item.gameObject.SetActive(false);
        if (content == null) content = At<RectTransform>("FoldersScrollView/Viewport/Content");
        ConfigureScroll(viewport);
    }
    void ConfigureScroll(RectTransform viewport)
    {
        scroll.viewport = viewport; scroll.content = content;
        scroll.horizontal = false; scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 30;
        foreach (var group in content.GetComponents<LayoutGroup>()) group.enabled = false;
        var fitter = content.GetComponent<ContentSizeFitter>(); if (fitter != null) fitter.enabled = false;
        content.anchorMin = content.anchorMax = new Vector2(0, 1); content.pivot = new Vector2(0, 1);
        content.anchoredPosition = Vector2.zero;
        // Transparent raycast area lets dragging start between items.
        var background = viewport.GetComponent<Image>(); if (background != null) background.raycastTarget = true;
    }
    void ClearRows()
    {
        foreach (var row in generated) { row.SetActive(false); Destroy(row); }
        generated.Clear();
    }
    void RefreshFolders(string selectedId = null)
    {
        ClearRows();
        float requiredHeight = scroll.viewport.rect.height;
        var visibleFolders = folders.Where(f => (f.Quarter == 0 || f.Quarter == sortQuarter.value + 1) && (string.IsNullOrEmpty(f.Subject) || string.Equals(f.Subject, sortSubject.options[sortSubject.value].text, StringComparison.OrdinalIgnoreCase))).ToList();
        for (int i = 0; i < visibleFolders.Count; i++)
        {
            var folder = visibleFolders[i];
            var row = Instantiate(template, content); row.name = "Folder_" + folder.Id; row.SetActive(true);
            var rect = (RectTransform)row.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
            int slot = i % folderPositions.Length;
            rect.anchoredPosition = folderPositions[slot] - new Vector2(0, i / folderPositions.Length * folderBlockHeight);
            requiredHeight = Mathf.Max(requiredHeight, -rect.anchoredPosition.y + folderBottomExtents[slot] + folderPadding);
            var entry = row.GetComponent<TeacherFolderEntry>();
            if (entry == null) entry = row.AddComponent<TeacherFolderEntry>();
            entry.Setup(folder.Name, () =>
            {
                if (busy) return;
                TeacherModuleStore.SelectedFolderId = folder.Id; TeacherModuleStore.SelectedOwner = folder.Owner;
                Navigate("FolderScene");
            });
            generated.Add(row);
        }
        content.sizeDelta = new Vector2(scroll.viewport.rect.width, requiredHeight);
        Canvas.ForceUpdateCanvases();
        scroll.StopMovement();
        content.anchoredPosition = Vector2.zero;
        RestoreScroll();
    }
    void Progress(float value)
    {
        if (this == null) return;
        if (uploadPopup != null && uploadPopup.activeSelf)
        {
            value = Mathf.Clamp01(value);
            progress.value = value;
            if (popupPercent != null) popupPercent.text = Mathf.FloorToInt(value * 100) + "%";
            Message("Uploading module... " + Mathf.FloorToInt(value * 100) + "%");
        }
        else if (progress != null && uploadScene) { progress.value = value; if (percent != null) percent.text = Mathf.FloorToInt(value * 100) + "%"; }
        else if (fileName != null) fileName.text = "Uploading module... " + Mathf.FloorToInt(value * 100) + "%";
    }
    static void SetGrades(TMP_Dropdown dropdown, bool all)
    {
        dropdown.ClearOptions(); var labels = Enumerable.Range(1, 6).Select(g => "Grade " + g).ToList();
        if (all) labels.Insert(0, "All Grade Levels");
        dropdown.AddOptions(labels); dropdown.SetValueWithoutNotify(0); dropdown.RefreshShownValue();
    }

    void UpdateQuarterIndicator(TeacherModuleFolder folder)
    {
        var indicator = GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "QuarterIndicator");
        if (indicator == null) return;
        string[] names = { "1stQuarter", "2ndQuarter", "3rdQuarter" };
        for (int i = 0; i < names.Length; i++)
        {
            var icon = indicator.Find(names[i]);
            if (icon != null) icon.gameObject.SetActive(folder != null && folder.Quarter == i + 1);
        }
    }
    void SetupFolder()
    {
        status = At<TMP_Text>("Title Of Folder");
        UpdateQuarterIndicator(null);
        search = At<TMP_InputField>("InputField (TMP)");
        filter = At<TMP_Dropdown>("Dropdown"); SetGrades(filter, true);
        RestoreFilters();
        editPopup = Obj("EditPopUp"); archivePopup = Obj("ArchivePopUp");
        editPopup.SetActive(false); archivePopup.SetActive(false);
        deleteFolderPopup = Obj("DeleteFolderPopUp");
        deleteFolderPopup.SetActive(false);
        Bind("Buttons/DeleteFolderBtn", () =>
        {
            if (string.IsNullOrEmpty(currentFolder)) return;
            ClosePopups();
            ShowPopup(deleteFolderPopup);
        });
        Bind("DeleteFolderPopUp/Closebtn", ClosePopups);
        Bind("DeleteFolderPopUp/Cancelbtn", ClosePopups);
        Bind("DeleteFolderPopUp/Yesbtn", () => Run(DeleteCurrentFolder));
        editTitle = At<TMP_InputField>("EditPopUp/ExistingModuleName"); editTitle.characterLimit = 100;
        editFolder = At<TMP_Dropdown>("EditPopUp/Folder Options ");
        editGrade = At<TMP_Dropdown>("EditPopUp/CurrentLevelPutted"); SetGrades(editGrade, false);
        fileName = editPopup.GetComponentsInChildren<TMP_Text>(true).First(t => t.name == "Current File Name");
        Bind("Buttons/BackBtn", () => SceneReturnHistory.GoBack("UploadModuleScene"));
        Bind("Buttons/SettingsBtn", () => Navigate("SettingsScene"));
        Bind("Buttons/ArchivesBtn", () => Navigate("ArchiveScene"));
        Bind("EditPopUp/Button", ClosePopups); Bind("EditPopUp/CancelBtn", ClosePopups);
        Bind("ArchivePopUp/CloseBtn", ClosePopups); Bind("ArchivePopUp/CancelBtn", ClosePopups);

        Bind("EditPopUp/ReplaceFileBtn", () => Run(async () =>
        {
            string path = await picker.Pick(); lifetime.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(path)) return;
            ModuleFile.Validate(path); replacement = path;
            fileName.text = System.IO.Path.GetFileName(path);
        }));
        Bind("EditPopUp/UploadBtn", () => Run(async () =>
        {
            RequireSelectedFolder();
            var change = Copy(selected);
            change.Title = editTitle.text; change.FolderId = folders[editFolder.value].Id; change.Grade = editGrade.value + 1;
            await store.Save(change, replacement, lifetime.Token, Progress, TeacherModuleStore.SelectedOwner);
            lifetime.Token.ThrowIfCancellationRequested();
            modules.RemoveAll(m => m.Id == change.Id);
            if (change.FolderId == currentFolder) modules.Add(change);
            modules = modules.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
            ClosePopups(); RenderModules();
        }));
        Bind("ArchivePopUp/ArchiveBtn", () => Run(() => SetArchived(true)));
        search.onValueChanged.AddListener(_ => { if (!busy) RenderModules(); });
        filter.onValueChanged.AddListener(_ => { if (!busy) RenderModules(); });
        scroll = At<ScrollRect>("Scroll View"); content = At<RectTransform>("Scroll View/Viewport/Content");
        // Reuse the authored row, including its artwork, labels and buttons.
        template = Obj("ModuieInsidethefolder");
        foreach (Transform row in transform)
            if (row.name.StartsWith("ModuieInsidethefolder", StringComparison.Ordinal)) row.gameObject.SetActive(false);
        foreach (Transform row in content) row.gameObject.SetActive(false);
        modalBlocker = new GameObject("Folder modal input blocker", typeof(RectTransform), typeof(Image));
        modalBlocker.transform.SetParent(transform, false);
        var blockerRect = (RectTransform)modalBlocker.transform;
        blockerRect.anchorMin = Vector2.zero; blockerRect.anchorMax = Vector2.one;
        blockerRect.offsetMin = blockerRect.offsetMax = Vector2.zero;
        modalBlocker.GetComponent<Image>().color = Color.clear;
        modalBlocker.SetActive(false);
        foreach (var popup in new[] { editPopup, archivePopup, deleteFolderPopup })
            foreach (var graphic in popup.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = graphic.GetComponentInParent<Selectable>(true) != null;
        ConfigureScroll(At<RectTransform>("Scroll View/Viewport"));
        SetupFolderUpload();
    }
    void SetupFolderUpload()
    {
        uploadPopup = Obj("UploadModulePopUp");
        uploadPopup.SetActive(false);
        title = At<TMP_InputField>("UploadModulePopUp/NameOftheModule");
        title.characterLimit = 100;
        linkModule = uploadPopup.GetComponentsInChildren<TMP_InputField>(true).FirstOrDefault(t => t.name == "LinkModule");
        grade = At<TMP_Dropdown>("UploadModulePopUp/GradeSelection");
        SetGrades(grade, false);
        progress = At<Slider>("UploadModulePopUp/UploadProgressBar");
        progress.minValue = 0; progress.maxValue = 1; progress.wholeNumbers = false;
        progress.interactable = false;
        popupPercent = At<TMP_Text>("UploadModulePopUp/PercentOfTheUploadingModule");
        if (popupPercent != null)
        {
            popupPercent.gameObject.SetActive(true);
            popupPercent.enabled = true;
            popupPercent.transform.SetAsLastSibling();
            popupPercent.richText = false;
            popupPercent.raycastTarget = false;
            popupPercent.text = "0%";
        }
        uploadPrompt = "Select a PDF, image, or video up to 25 MB";
        if (popupStatus != null)
        {
            if (!string.IsNullOrWhiteSpace(popupStatus.text))
                uploadPrompt = popupStatus.text;
            popupStatus.enableAutoSizing = true;
            popupStatus.fontSizeMax = popupStatus.fontSize;
            popupStatus.fontSizeMin = 10;
        }
        Bind("Buttons/UploadModuleBtn", () =>
        {
            ClosePopups();
            title.SetTextWithoutNotify("");
            if (linkModule != null) linkModule.SetTextWithoutNotify("");
            grade.SetValueWithoutNotify(0); grade.RefreshShownValue();
            progress.value = 0;
            if (popupPercent != null)
            {
                popupPercent.gameObject.SetActive(true);
                popupPercent.enabled = true;
                popupPercent.text = "0%";
            }
            // Keep the progress display visible before a file is selected.
            progress.gameObject.SetActive(true);
            ShowPopup(uploadPopup);
            popupPercent.transform.SetAsLastSibling();
            popupPercent.ForceMeshUpdate();
            Message(uploadPrompt);
        });
        Bind("UploadModulePopUp/CloseBtn", ClosePopups);
        Bind("UploadModulePopUp/UploadBtn", () => Run(UploadIntoCurrentFolder));
        foreach (var graphic in uploadPopup.GetComponentsInChildren<Graphic>(true))
            graphic.raycastTarget = graphic.GetComponentInParent<Selectable>(true) != null;
    }

    async Task UploadIntoCurrentFolder()
    {
        RequireSelectedFolder();
        var destination = folders.FirstOrDefault(f => f.Id == currentFolder && f.Owner == TeacherModuleStore.SelectedOwner);
        if (destination == null) throw new InvalidOperationException("Open a valid folder before uploading a module.");
        var module = new TeacherPdfModule
        {
            Title = TeacherModuleStore.ValidName(title.text),
            FolderId = destination.Id,
            Grade = grade.value + 1
        };
        string path = null;
        string link = linkModule == null ? "" : linkModule.text.Trim();
        if (link.Length > 0)
            module.LinkUrl = ModuleFile.ValidateLink(link);
        else
        {
            path = await picker.Pick();
            lifetime.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(path)) { Message("Selection cancelled."); return; }
            ModuleFile.Validate(path);
        }
        progress.gameObject.SetActive(true); Progress(0);
        try
        {
            await store.Save(module, path, lifetime.Token, Progress, destination.Owner);
            lifetime.Token.ThrowIfCancellationRequested();
            modules.RemoveAll(m => m.Id == module.Id);
            modules.Add(module);
            modules = modules.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
            // Reveal the new module even if the list was previously filtered.
            search.SetTextWithoutNotify("");
            filter.SetValueWithoutNotify(0); filter.RefreshShownValue();
            RenderModules();
            title.SetTextWithoutNotify("");
            if (linkModule != null) linkModule.SetTextWithoutNotify("");
            Message("Module uploaded successfully.");
        }
        catch
        {
            if (this != null) Progress(0);
            throw;
        }
    }
    async Task SetArchived(bool archived)
    {
        RequireSelectedFolder();
        var change = Copy(selected);
        change.Archived = archived;
        await store.Save(change, null, lifetime.Token, null, TeacherModuleStore.SelectedOwner);
        lifetime.Token.ThrowIfCancellationRequested();
        modules.RemoveAll(m => m.Id == change.Id);
        modules.Add(change);
        modules = modules.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
        ClosePopups(); RenderModules();
    }

    async Task DeleteCurrentFolder()
    {
        ClosePopups();
        RequireSelectedFolder();
        Message("Deleting folder...");
        await store.DeleteFolder(currentFolder, TeacherModuleStore.SelectedOwner);
        lifetime.Token.ThrowIfCancellationRequested();
        TeacherModuleStore.SelectedFolderId = null;
        TeacherModuleStore.SelectedOwner = null;
        SceneReturnHistory.GoBack("UploadModuleScene");
    }

    void SetupArchive()
    {
        archiveScene = true;
        status = At<TMP_Text>("NameOfTheArchiveModule");
        search = At<TMP_InputField>("SearchModule");
        filter = At<TMP_Dropdown>("Dropdown"); SetGrades(filter, true);
        RestoreFilters();
        archivePopup = Obj("UndoConfirmationPopup");
        ClosePopups();
        Bind("Buttons/Back", () => SceneReturnHistory.GoBack("FolderScene"));
        Bind("Buttons/Settings", () => Navigate("SettingsScene"));
        Bind("UndoConfirmationPopup/Cancel", ClosePopups);
        Bind("UndoConfirmationPopup/Undo", () => Run(() => SetArchived(false)));
        search.onValueChanged.AddListener(_ => { if (!busy) RenderModules(); });
        filter.onValueChanged.AddListener(_ => { if (!busy) RenderModules(); });
        scroll = At<ScrollRect>("Scroll View");
        content = At<RectTransform>("Scroll View/Viewport/Content");
        template = Obj("Scroll View/RowOfTheArchiveModuleInThatFolder");
        foreach (Transform row in scroll.transform)
            if (row.name.StartsWith("RowOfTheArchiveModuleInThatFolder", StringComparison.Ordinal)) row.gameObject.SetActive(false);
        foreach (Transform row in content) row.gameObject.SetActive(false);
        ConfigureScroll(At<RectTransform>("Scroll View/Viewport"));
        modalBlocker = new GameObject("Archive modal input blocker", typeof(RectTransform), typeof(Image));
        modalBlocker.transform.SetParent(transform, false);
        var rect = (RectTransform)modalBlocker.transform;
        rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        modalBlocker.GetComponent<Image>().color = Color.clear;
        modalBlocker.SetActive(false);
        foreach (var graphic in archivePopup.GetComponentsInChildren<Graphic>(true))
            graphic.raycastTarget = graphic.GetComponentInParent<Selectable>(true) != null;
    }

    static TeacherPdfModule Copy(TeacherPdfModule item) => new TeacherPdfModule
    {
        Id = item.Id, Title = item.Title, FolderId = item.FolderId, Grade = item.Grade,
        FileName = item.FileName, StoragePath = item.StoragePath, LinkUrl = item.LinkUrl, Archived = item.Archived, Revision = item.Revision
    };
    void ClosePopups()
    {
        if (editPopup != null) editPopup.SetActive(false);
        if (archivePopup != null) archivePopup.SetActive(false);
        if (deleteFolderPopup != null) deleteFolderPopup.SetActive(false);

        if (uploadPopup != null) uploadPopup.SetActive(false);
        replacement = null;
        if (modalBlocker != null) modalBlocker.SetActive(false);
        selected = null;
    }
    async Task ReloadModules()
    {
        modules = await ReadWithTimeout(store.Modules(currentFolder, TeacherModuleStore.SelectedOwner)); lifetime.Token.ThrowIfCancellationRequested(); RenderModules();
    }
    void ShowPopup(GameObject popup)
    {
        modalBlocker.SetActive(true); modalBlocker.transform.SetAsLastSibling();
        popup.SetActive(true); popup.transform.SetAsLastSibling();
    }
    void RenderModules()
    {
        if (currentFolder == null) return;
        ClearRows();
        var items = modules.Where(m => m.Archived == archiveScene && m.FolderId == currentFolder
            && (filter.value == 0 || m.Grade == filter.value)
            && (m.Title ?? "").IndexOf(search.text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        Message(folders.First(f => f.Id == currentFolder).Name);
        Canvas.ForceUpdateCanvases();
        float stride = scroll.viewport.rect.height / (archiveScene ? 3f : 4f);
        content.sizeDelta = new Vector2(scroll.viewport.rect.width, Math.Max(scroll.viewport.rect.height, items.Count * stride));
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var row = Instantiate(template, content); row.name = "Module_" + item.Id;
            var rect = (RectTransform)row.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, 1);
            // Authored controls are centered 16.3 units above the row origin.
            rect.anchoredPosition = new Vector2(0, -(i + .5f) * stride + (archiveScene ? 17f : -16.3f));
            var label = row.transform.Find(archiveScene ? "NameOfTheArchiveModule" : "NameOfTheModule").GetComponent<TMP_Text>();
            label.richText = false; label.text = item.Title;
            row.transform.Find(archiveScene ? "Grade" : "Grade Level").GetComponent<TMP_Text>().text = "Grade " + item.Grade;
            foreach (var graphic in row.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = graphic.GetComponentInParent<Button>(true) != null;
            if (archiveScene)
                Bind(row.transform.Find("Button").GetComponent<Button>(), () => { ClosePopups(); selected = item; ShowPopup(archivePopup); });
            else
                Bind(row.transform.Find("EditBtn").GetComponent<Button>(), () => OpenEdit(item));
            if (!archiveScene)
                Bind(row.transform.Find("Archivebtn").GetComponent<Button>(), () => { ClosePopups(); selected = item; ShowPopup(archivePopup); });
            row.SetActive(true); generated.Add(row);
        }
        scroll.StopMovement(); RestoreScroll();
    }
    bool restoredScroll;
    void RestoreFilters()
    {
        var location = SceneReturnHistory.Restore(this, (position: 1f, query: string.Empty, grade: 0));
        search.SetTextWithoutNotify(location.query);
        filter.SetValueWithoutNotify(location.grade);
    }

    void RestoreScroll()
    {
        var location = SceneReturnHistory.Restore(this, (position: 1f, query: string.Empty, grade: 0));
        scroll.verticalNormalizedPosition = restoredScroll ? 1f : location.position;
        if (generated.Count > 0)
            restoredScroll = true;
    }
    void RequireSelectedFolder()
    {
        if (store == null || string.IsNullOrEmpty(currentFolder) || string.IsNullOrEmpty(TeacherModuleStore.SelectedOwner))
            throw new InvalidOperationException("Open a folder from Upload Modules before changing it.");
    }
    void OpenEdit(TeacherPdfModule item)
    {
        ClosePopups(); selected = item; replacement = null; ShowPopup(editPopup); editTitle.text = item.Title;
        editFolder.ClearOptions(); editFolder.AddOptions(folders.Select(f => f.Name).ToList());
        editFolder.SetValueWithoutNotify(Math.Max(0, folders.FindIndex(f => f.Id == item.FolderId))); editFolder.RefreshShownValue();
        editGrade.SetValueWithoutNotify(item.Grade - 1); editGrade.RefreshShownValue(); fileName.richText = false; fileName.text = item.FileName;
    }
    void OnDestroy() { lifetime.Cancel(); lifetime.Dispose(); }
}
