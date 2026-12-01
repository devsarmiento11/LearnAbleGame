using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Both student scenes reuse their authored icons, labels, buttons and backgrounds.
public sealed class StudentModuleScene : MonoBehaviour
{
    readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    readonly List<GameObject> generated = new List<GameObject>();
    StudentModuleStore store;
    StudentModuleFolder folder;
    StudentPdfDownload exporter;
    StudentModulePreview preview;
    ScrollRect scroll;
    RectTransform content;
    GameObject template;
    TMP_Text status;
    Vector2[] slots;
    float pageHeight;
    TMP_Dropdown sorting, subjectSorting;
    int selectedQuarter, subjectMode;
    static int sortMode;
    List<StudentModuleFolder> loadedFolders;
    List<TeacherPdfModule> loadedModules;
    bool folderScene, busy, ready;

    void Start()
    {
        if (!enabled) return;
        try { Setup(); Reload(); }
        catch (Exception error) { Debug.LogException(error); Message("Unable to prepare module controls."); }
    }

    void Setup()
    {
        folderScene = gameObject.scene.name == "OtherModuleFolderScene";
        scroll = transform.Find(folderScene ? "Module ScrollView" : "Existing Folder ScrollView").GetComponent<ScrollRect>();
        var viewport = (RectTransform)scroll.transform.Find("Viewport");
        content = (RectTransform)viewport.Find("Content");
        var container = folderScene ? transform.Find("Modules") : scroll.transform.Find("Folders");
        Canvas.ForceUpdateCanvases();
        var originals = container.Cast<Transform>().OrderByDescending(t => Mathf.Round(t.position.y * 10))
            .ThenBy(t => t.position.x).ToArray();
        template = originals[0].gameObject;
        slots = originals.Select(t => (Vector2)viewport.InverseTransformPoint(t.position)
            - new Vector2(viewport.rect.xMin, viewport.rect.yMax)).ToArray();
        var label = template.GetComponentInChildren<TMP_Text>(true);

        // The six folder labels extend just below the authored mask. Expand only
        // its invisible lower edge so all six original positions fit on page one.
        float bottom = slots.Min(p => p.y) + label.rectTransform.anchoredPosition.y - label.rectTransform.rect.height / 2;
        float required = Mathf.Max(viewport.rect.height, -bottom + 8);
        viewport.offsetMin -= new Vector2(0, required - viewport.rect.height);
        Canvas.ForceUpdateCanvases();
        pageHeight = viewport.rect.height;
        foreach (var original in originals) original.gameObject.SetActive(false);
        foreach (Transform child in content) child.gameObject.SetActive(false);
        foreach (var layout in content.GetComponents<LayoutGroup>()) layout.enabled = false;
        var fitter = content.GetComponent<ContentSizeFitter>();
        if (fitter != null) fitter.enabled = false;
        content.anchorMin = content.anchorMax = content.pivot = new Vector2(0, 1);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = new Vector2(viewport.rect.width, pageHeight);
        scroll.viewport = viewport; scroll.content = content;
        scroll.horizontal = false; scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.inertia = true; scroll.scrollSensitivity = 35;
        var hitArea = viewport.GetComponent<Image>();
        if (hitArea == null) hitArea = viewport.gameObject.AddComponent<Image>();
        var mask = viewport.GetComponent<Mask>();
        // A stencil mask needs an opaque graphic even when that graphic is hidden.
        hitArea.color = mask != null ? Color.white : Color.clear;
        hitArea.raycastTarget = true;
        if (mask != null) mask.showMaskGraphic = false;
        if (mask == null && viewport.GetComponent<RectMask2D>() == null)
            viewport.gameObject.AddComponent<RectMask2D>();
        // Decorative graphics must not cover the ScrollView's touch surface.
        foreach (var graphic in GetComponentsInChildren<Graphic>(true))
            if (graphic.transform != viewport && graphic.GetComponentInParent<Selectable>(true) == null)
                graphic.raycastTarget = false;

        // Transient messages use the existing label's font and style, with no new
        // permanent controls or artwork. Tapping an error/empty state retries.
        status = Instantiate(label, viewport);
        status.name = "ModuleStatus"; status.gameObject.SetActive(true);
        status.rectTransform.anchorMin = status.rectTransform.anchorMax = new Vector2(.5f, .5f);
        status.rectTransform.anchoredPosition = Vector2.zero;
        status.rectTransform.sizeDelta = new Vector2(viewport.rect.width - 40, 100);
        status.richText = false; status.enableAutoSizing = true;
        status.fontSizeMin = 14; status.fontSizeMax = label.fontSize;
        status.raycastTarget = true;
        var retry = status.gameObject.AddComponent<Button>();
        retry.targetGraphic = status; retry.transition = Selectable.Transition.None;
        retry.onClick.AddListener(Reload);
        var exportObject = new GameObject("StudentPdfDownload_" + Guid.NewGuid().ToString("N"));
        exportObject.transform.SetParent(transform, false);
        exporter = exportObject.AddComponent<StudentPdfDownload>();
        if (folderScene)
        {
            preview = gameObject.AddComponent<StudentModulePreview>();
            preview.Initialize(transform, exporter, label);
        }
        sorting = GetComponentsInChildren<TMP_Dropdown>(true)
            .FirstOrDefault(d => d.name == "DropdownSorting");
        if (sorting != null)
        {
            sortMode = SceneReturnHistory.Restore(this, (sort: sortMode, position: 1f)).sort;
            sorting.SetValueWithoutNotify(sortMode);
            sorting.onValueChanged.AddListener(ChangeSorting);
        }
        if (!folderScene)
        {
            selectedQuarter = StudentModuleStore.SelectedQuarter;
            var saved = SceneReturnHistory.Restore(this, (quarter: selectedQuarter, subject: 0, sort: sortMode, position: 1f));
            subjectMode = saved.quarter == selectedQuarter ? saved.subject : 0;
            if (saved.quarter == selectedQuarter) sortMode = saved.sort;
            if (sorting != null) sorting.SetValueWithoutNotify(sortMode);
            subjectSorting = GetComponentsInChildren<TMP_Dropdown>(true)
                .FirstOrDefault(d => d.name.Trim() == "SubjectSorting");
            if (subjectSorting != null)
            {
                subjectSorting.SetValueWithoutNotify(subjectMode);
                subjectSorting.RefreshShownValue();
                subjectSorting.onValueChanged.AddListener(value =>
                {
                    subjectMode = value;
                    if (loadedFolders != null) RenderFolders(loadedFolders);
                });
            }
            var indicator = GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "QuarterIndicator");
            if (indicator != null)
            {
                string[] names = { "1stQuarter", "2ndQuarter", "3rdQuarter" };
                for (int i = 0; i < names.Length; i++)
                {
                    var icon = indicator.Find(names[i]);
                    if (icon != null) icon.gameObject.SetActive(selectedQuarter == i + 1);
                }
            }
        }
        ready = true;
    }

    void ChangeSorting(int value)
    {
        sortMode = value;
        if (folderScene && loadedModules != null) RenderModules(loadedModules);
        else if (!folderScene && loadedFolders != null) RenderFolders(loadedFolders);
    }

    void Message(string message)
    {
        if (status == null) return;
        status.text = message;
        status.gameObject.SetActive(!string.IsNullOrEmpty(message));
        status.transform.SetAsLastSibling();
    }

    async void Reload()
    {
        if (busy || !ready || (preview != null && (preview.IsOpen || preview.IsSaving))) return;
        busy = true;
        try
        {
            Message("Loading modules...");
            store = await StudentModuleStore.Open(lifetime.Token);
            if (folderScene)
            {
                folder = StudentModuleStore.SelectedBy == store.UserId ? StudentModuleStore.SelectedFolder : null;
                if (folder == null) { SceneManager.LoadScene("OtherModulesScene"); return; }
                var modules = await store.Modules(folder, lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested(); RenderModules(modules);
            }
            else
            {
                var folders = await store.Folders(lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested(); RenderFolders(folders);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (this != null)
            {
                Clear();
                Message(ErrorMessage(error) + "\nTap here to retry.");
                Debug.LogWarning("Student modules: " + error.GetBaseException().Message);
            }
        }
        finally { if (this != null) busy = false; }
    }

    static string ErrorMessage(Exception error)
    {
        var root = error.GetBaseException();
        if (root is InvalidOperationException) return root.Message;
        if (root is Firebase.Firestore.FirestoreException firestore && firestore.ErrorCode == Firebase.Firestore.FirestoreError.PermissionDenied)
            return "Module access is unavailable. Ask your teacher to check your account and module permissions.";
        return "Unable to load modules. Check your internet connection.";
    }

    void Clear()
    {
        foreach (var row in generated) { row.SetActive(false); Destroy(row); }
        generated.Clear();
    }

    void BeginRows(int count)
    {
        Clear();
        // Six folders (two rows) or three PDFs (one row) per visible page.
        int capacity = folderScene ? 3 : 6;
        content.sizeDelta = new Vector2(scroll.viewport.rect.width, Mathf.Max(1, Mathf.CeilToInt(count / (float)capacity)) * pageHeight);
        scroll.StopMovement(); content.anchoredPosition = Vector2.zero;
        scroll.verticalNormalizedPosition = 1;
        Message("");
    }

    Button AddRow(int index, string name, string caption)
    {
        var row = Instantiate(template, content); row.name = name;
        var rect = (RectTransform)row.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
        rect.anchoredPosition = slots[index % slots.Length] - new Vector2(0, index / slots.Length * pageHeight);
        var label = row.GetComponentInChildren<TMP_Text>(true);
        label.richText = false; label.text = caption;
        label.enableAutoSizing = false;
        label.alignment = TextAlignmentOptions.Center;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.rectTransform.anchoredPosition = new Vector2(0, label.rectTransform.anchoredPosition.y);
        // Keep long module titles inside their own column.
        if (folderScene)
        {
            label.fontSize = 32f;
            label.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 220);
        }
        var button = row.GetComponent<Button>() ?? row.AddComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();
        button.targetGraphic = row.GetComponent<Image>();
        foreach (var graphic in row.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = true;
        row.SetActive(true); generated.Add(row);
        return button;
    }

    void RenderFolders(List<StudentModuleFolder> folders)
    {
        loadedFolders = folders;
        string subject = subjectSorting != null && subjectMode >= 0 && subjectMode < subjectSorting.options.Count
            ? subjectSorting.options[subjectMode].text.Trim() : string.Empty;
        folders = folders.Where(f => f.Quarter == selectedQuarter &&
            (string.IsNullOrEmpty(subject) || string.Equals(f.Subject?.Trim(), subject, StringComparison.OrdinalIgnoreCase))).ToList();
        var ordered = sortMode == 1
            ? folders.OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            : sortMode == 2
                ? folders.OrderByDescending(f => f.CreatedAt).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                : folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
        folders = ordered.ThenBy(f => f.Owner, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal).ToList();
        BeginRows(folders.Count);
        for (int i = 0; i < folders.Count; i++)
        {
            var item = folders[i];
            AddRow(i, "Folder_" + item.Owner + "_" + item.Id, item.Name).onClick.AddListener(() =>
            {
                if (busy) return;
                SceneReturnHistory.Save(this, (selectedQuarter, subjectMode, sortMode, scroll.verticalNormalizedPosition));
                StudentModuleStore.SelectedFolder = item; StudentModuleStore.SelectedBy = store.UserId;
                SceneManager.LoadScene("OtherModuleFolderScene");
            });
        }
        if (!restoredFolderScroll && folders.Count > 0)
        {
            Canvas.ForceUpdateCanvases();
            var saved = SceneReturnHistory.Restore(this, (quarter: selectedQuarter, subject: subjectMode, sort: sortMode, position: 1f));
            scroll.verticalNormalizedPosition = saved.quarter == selectedQuarter ? saved.position : 1f;
            restoredFolderScroll = true;
        }
        if (folders.Count == 0) Message("No folders for this quarter and subject yet.\nTap to refresh.");
    }

    bool restoredFolderScroll;

    void RenderModules(List<TeacherPdfModule> modules)
    {
        loadedModules = modules;
        // Defence in depth: never render wrong-grade, archived or foreign-folder rows.
        var items = modules.Where(m => m.Grade == store.Grade && !m.Archived && m.FolderId == folder.Id).ToList();
        var ordered = sortMode == 1
            ? items.OrderByDescending(m => m.Title, StringComparer.OrdinalIgnoreCase)
            : sortMode == 2
                ? items.OrderByDescending(m => m.CreatedAt?.ToDateTime() ?? DateTime.MinValue)
                    .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase);
        items = ordered.ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        BeginRows(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            AddRow(i, "Module_" + item.Id, item.Title).onClick.AddListener(() =>
            {
                if (!busy) preview.Open(store, folder, item);
            });
        }
        if (items.Count == 0) Message("No Grade " + store.Grade + " modules in this folder yet.\nTap to refresh.");
    }

    void OnApplicationFocus(bool focused) { if (focused && ready && !busy) Reload(); }
    void OnDestroy() { lifetime.Cancel(); lifetime.Dispose(); }
}
