using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Firebase.Extensions;
using Firebase.Firestore;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class StudentProfileTabManager : MonoBehaviour
{
    [Header("PANELS")]
    public GameObject profilePanel;
    public GameObject recentActivityPanel;
    public GameObject gradesPanel;

    [Header("RECENT ACTIVITY")]
    [Tooltip("Row prefab containing ActivityText and LevelText.")]
    public GameObject activityRowPrefab;

    [Header("PROFILE SUBJECT FILTER")]
    public TMP_Dropdown subjectDropdown;

    [Header("RECENT ACTIVITY SUBJECT FILTER")]
    public TMP_Dropdown recentSubjectDropdown;

    private ListenerRegistration activityListener;
    private GameObject rowTemplate;
    private Transform profileContent;
    private Transform recentContent;
    private readonly List<ActivitySummary> profileSummaries = new List<ActivitySummary>();
    private string selectedSubject = "All Subjects";
    private readonly List<ActivityRecord> recentRecords = new List<ActivityRecord>();
    private string selectedRecentSubject = "All Subjects";
    private int activeTab;

    private void Start()
    {
        var location = SceneReturnHistory.Restore(this, (tab: 0, profileFilter: 0, activityFilter: 0));
        PrepareRows();
        StyleGradeValues();
        StyleRecentActivityText(recentActivityPanel.transform, "ActivityHeader", "LevelHeader", true);
        subjectDropdown = PrepareSubjectDropdown(profilePanel, subjectDropdown, 105);
        subjectDropdown.onValueChanged.AddListener(OnSubjectChanged);
        recentSubjectDropdown = PrepareSubjectDropdown(recentActivityPanel, recentSubjectDropdown, 136);
        recentSubjectDropdown.onValueChanged.AddListener(OnRecentSubjectChanged);
        subjectDropdown.value = location.profileFilter;
        recentSubjectDropdown.value = location.activityFilter;
        if (location.tab == 1) ShowRecentActivity();
        else if (location.tab == 2) ShowGrades();
        else ShowProfile();
        PrepareProfileTable();
        LoadStudentData();
    }

    private void OnDestroy()
    {
        activityListener?.Stop();
        if (subjectDropdown != null)
            subjectDropdown.onValueChanged.RemoveListener(OnSubjectChanged);
        if (recentSubjectDropdown != null)
            recentSubjectDropdown.onValueChanged.RemoveListener(OnRecentSubjectChanged);
    }

    public void ShowProfile()
    {
        profilePanel.SetActive(true);
        recentActivityPanel.SetActive(false);
        gradesPanel.SetActive(false);
        activeTab = 0;
        SaveLocation();
    }

    public void ShowRecentActivity()
    {
        profilePanel.SetActive(false);
        recentActivityPanel.SetActive(true);
        gradesPanel.SetActive(false);
        activeTab = 1;
        SaveLocation();
    }

    public void ShowGrades()
    {
        profilePanel.SetActive(false);
        recentActivityPanel.SetActive(false);
        gradesPanel.SetActive(true);
        activeTab = 2;
        SaveLocation();
    }

    private void SaveLocation()
    {
        if (subjectDropdown != null && recentSubjectDropdown != null)
            SceneReturnHistory.Save(this, (activeTab, subjectDropdown.value, recentSubjectDropdown.value));
    }

    private void PrepareRows()
    {
        profileContent = Find(profilePanel.transform, "Content");
        recentContent = Find(recentActivityPanel.transform, "Content");
        rowTemplate = Find(profilePanel.transform, "ProfileRow")?.gameObject;

        GameObject sampleRecentRow = Find(recentActivityPanel.transform, "RecentActivityRow")?.gameObject;
        if (sampleRecentRow != null)
            sampleRecentRow.SetActive(false);
        if (rowTemplate != null)
            rowTemplate.SetActive(false);
    }

    private TMP_Dropdown PrepareSubjectDropdown(GameObject panel, TMP_Dropdown dropdown, float y)
    {
        if (dropdown == null)
            dropdown = panel.GetComponentInChildren<TMP_Dropdown>(true);

        if (dropdown == null)
        {
            dropdown = ScoreSubjectDropdown.Create(panel.transform,
                TMP_Settings.defaultFontAsset, null);
            var rect = (RectTransform)dropdown.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(0, y);
            rect.sizeDelta = new Vector2(200, 28);
            Find(rect, "ActivityHeading").gameObject.SetActive(false);
            dropdown.captionText.rectTransform.offsetMin = new Vector2(10, 0);

            Transform arrow = Find(rect, "SubjectArrow");
            arrow.GetComponent<UnityEngine.UI.Image>().enabled = false;
            var arrowText = arrow.gameObject.AddComponent<TextMeshProUGUI>();
            arrowText.font = dropdown.captionText.font;
            arrowText.text = "v";
            arrowText.fontSize = 18;
            arrowText.alignment = TextAlignmentOptions.Center;
            arrowText.raycastTarget = false;
        }

        dropdown.ClearOptions();
        dropdown.AddOptions(new List<string>(ScoreSubjectFilter.Subjects));
        dropdown.SetValueWithoutNotify(0);
        dropdown.RefreshShownValue();
        return dropdown;
    }

    private void OnSubjectChanged(int index)
    {
        if (index < 0 || index >= ScoreSubjectFilter.Subjects.Length) return;
        selectedSubject = ScoreSubjectFilter.Subjects[index];
        SaveLocation();
        BuildProfileRows(profileSummaries);
    }

    private void OnRecentSubjectChanged(int index)
    {
        if (index < 0 || index >= ScoreSubjectFilter.Subjects.Length) return;
        selectedRecentSubject = ScoreSubjectFilter.Subjects[index];
        SaveLocation();
        BuildRecentRows(recentRecords);
    }

    private void LoadStudentData()
    {
        string userId = LoginSession.ProfileStudentId;
        if (string.IsNullOrWhiteSpace(userId))
        {
            SetStudentName(LoginSession.ProfileStudentName);
            Debug.LogWarning("No logged-in student ID is available for StudentProfileScene.");
            return;
        }

        FirebaseFirestore db = FirebaseFirestore.DefaultInstance;
        db.Collection(LearningDataStore.UsersCollection).Document(userId).GetSnapshotAsync()
            .ContinueWithOnMainThread(task =>
            {
                if (this == null) return;
                if (task.Status == TaskStatus.RanToCompletion && task.Result.Exists)
                    SetStudentName(GetStudentName(task.Result));
                else
                {
                    SetStudentName(LoginSession.ProfileStudentName);
                    Debug.LogError("Unable to load the logged-in student profile: " + task.Exception);
                }
            });

        activityListener = db.Collection(LearningDataStore.ActivityScoresCollection)
            .WhereEqualTo("userId", userId)
            .Listen(snapshot => { if (this != null) RebuildPanels(snapshot.Documents); });
        activityListener.ListenerTask.ContinueWithOnMainThread(task =>
        {
            if (this != null && task.IsFaulted)
            {
                RebuildPanels(new DocumentSnapshot[0]);
                Debug.LogWarning("Unable to load activity history. Check the connection and account access.");
            }
        });
    }

    private void SetStudentName(string value)
    {
        TMP_Text text = Find(profilePanel.transform, "StudentNameText")?.GetComponent<TMP_Text>();
        if (text != null)
            text.text = (string.IsNullOrWhiteSpace(value) ? "STUDENT" : value.Trim()).ToUpperInvariant();
    }

    private void RebuildPanels(IEnumerable<DocumentSnapshot> documents)
    {
        var records = new List<ActivityRecord>();
        var summaries = new Dictionary<string, ActivitySummary>(StringComparer.OrdinalIgnoreCase);

        foreach (DocumentSnapshot document in documents)
        {
            Dictionary<string, object> data = document.ToDictionary();
            var record = new ActivityRecord
            {
                Name = GetText(data, "activityName", "Unknown Activity"),
                Score = GetInt(data, "score"),
                Seconds = GetInt(data, "timeUsedSeconds"),
                CompletedAt = GetDate(data, "completedAt")
            };
            records.Add(record);

            if (!summaries.TryGetValue(record.Name, out ActivitySummary summary))
            {
                summary = new ActivitySummary(record.Name);
                summaries.Add(record.Name, summary);
            }
            summary.Add(record);
        }

        records.Sort((a, b) => b.CompletedAt.CompareTo(a.CompletedAt));
        profileSummaries.Clear();
        profileSummaries.AddRange(summaries.Values);
        BuildProfileRows(profileSummaries);
        recentRecords.Clear();
        recentRecords.AddRange(records);
        BuildRecentRows(recentRecords);
    }

    private void BuildProfileRows(IEnumerable<ActivitySummary> summaries)
    {
        ClearRows(profileContent);
        var ordered = new List<ActivitySummary>(summaries);
        ordered.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        foreach (ActivitySummary summary in ordered)
        {
            if (!ScoreSubjectFilter.Matches(summary.Name, selectedSubject)) continue;
            GameObject row = CreateRow(profileContent);
            if (row == null) return;
            FillRow(row, summary.Name, summary.Attempts.ToString(),
                FormatTime(summary.TotalSeconds), summary.Highest, summary.Lowest);
        }

        ResetScrollPosition(profileContent);
    }

    private static void ResetScrollPosition(Transform content)
    {
        if (content is RectTransform contentRect)
        {
            UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
            var scroll = content.GetComponentInParent<UnityEngine.UI.ScrollRect>(true);
            if (scroll != null)
            {
                scroll.StopMovement();
                scroll.verticalNormalizedPosition = 1;
            }
        }
    }

    private void BuildRecentRows(IEnumerable<ActivityRecord> records)
    {
        ClearRows(recentContent);
        foreach (ActivityRecord record in records)
        {
            if (!ScoreSubjectFilter.Matches(record.Name, selectedRecentSubject)) continue;
            GameObject row = CreateRecentActivityRow();
            if (row == null) return;
            SetText(row, "ActivityText", GetActivityName(record.Name));
            SetText(row, "LevelText", GetLevel(record.Name));
        }
        ResetScrollPosition(recentContent);
    }

    private GameObject CreateRecentActivityRow()
    {
        if (activityRowPrefab == null || recentContent == null)
        {
            Debug.LogError("StudentProfileTabManager: Activity Row prefab is not assigned.");
            return null;
        }

        GameObject row = Instantiate(activityRowPrefab, recentContent);
        row.name = "StudentActivityRow_Generated";
        StyleRecentActivityText(row.transform, "ActivityText", "LevelText", false);
        row.SetActive(true);
        return row;
    }

    private static void StyleRecentActivityText(Transform parent, string activityName, string levelName, bool isHeader)
    {
        var activity = Find(parent, activityName)?.GetComponent<TMP_Text>();
        if (activity != null)
            ApplyTableTextStyle(activity, isHeader);

        var level = Find(parent, levelName)?.GetComponent<TMP_Text>();
        if (level != null)
            ApplyTableTextStyle(level, isHeader);
    }

    private GameObject CreateRow(Transform parent)
    {
        if (rowTemplate == null || parent == null) return null;
        GameObject row = Instantiate(rowTemplate, parent);
        row.name = "StudentActivityRow_Generated";
        row.SetActive(true);
        StyleProfileRow(row);
        return row;
    }

    // One set of column boundaries for headers, rows and divider lines.
    private static readonly float[] ProfileColumns = { 0f, .13f, .35f, .43f, .57f, .71f, .86f, 1f };
    private static readonly string[] ProfileFields =
        { "Subject", "Activity", "Level", "LowestScore", "HighestScore", "TimeUsed", "Attempts" };
    private static readonly string[] ProfileHeaderLabels =
        { "Subject", "Activity", "Level", "Lowest Score", "Highest Score", "Time Used", "Attempts" };
    private static readonly Color ProfileDivider = new Color(.48f, .27f, .10f, .40f);

    private void PrepareProfileTable()
    {
        if (profileContent == null || rowTemplate == null) return;
        var scroll = profileContent.GetComponentInParent<ScrollRect>(true);
        if (scroll == null || scroll.viewport == null) return;
        RectTransform viewport = scroll.viewport;
        RectTransform panel = (RectTransform)profilePanel.transform;

        // Use the viewport's horizontal bounds for both the fixed header and scrolling cells.
        Canvas.ForceUpdateCanvases();
        Vector3[] corners = new Vector3[4];
        viewport.GetWorldCorners(corners);
        float left = panel.InverseTransformPoint(corners[0]).x;
        float right = panel.InverseTransformPoint(corners[3]).x;
        float bottom = panel.InverseTransformPoint(corners[0]).y;
        float bodyTop = panel.InverseTransformPoint(corners[1]).y;
        float headerTop = bodyTop + 45f;
        float width = right - left;
        if (width <= 0f) return;

        for (int i = 0; i < ProfileFields.Length; i++)
        {
            TMP_Text header = Find(panel, ProfileFields[i] + "Header")?.GetComponent<TMP_Text>();
            // Support the new scene header, including scenes saved before it was added.
            if (header == null && ProfileFields[i] == "Subject")
            {
                TMP_Text source = Find(panel, "ActivityHeader")?.GetComponent<TMP_Text>();
                if (source != null)
                {
                    header = Instantiate(source, panel);
                    header.gameObject.name = "SubjectHeader";
                }
            }
            if (header == null) continue;
            RectTransform rect = header.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.pivot = new Vector2(.5f, .5f);
            float cellLeft = Mathf.Lerp(left, right, ProfileColumns[i]);
            float cellRight = Mathf.Lerp(left, right, ProfileColumns[i + 1]);
            rect.localPosition = new Vector3((cellLeft + cellRight) * .5f,
                (headerTop + bodyTop) * .5f, 0f);
            rect.sizeDelta = new Vector2(cellRight - cellLeft - 8f, 42f);
            header.text = ProfileHeaderLabels[i];
            FitProfileCell(header, true);
        }

        for (int i = 1; i < ProfileColumns.Length - 1; i++)
        {
            float x = Mathf.Lerp(left, right, ProfileColumns[i]);
            AddProfileLine(panel, "ProfileColumnDivider" + i,
                new Vector2(x, (headerTop + bottom) * .5f),
                new Vector2(1.5f, headerTop - bottom));
        }
        AddProfileLine(panel, "ProfileHeaderDivider", new Vector2((left + right) * .5f, bodyTop),
            new Vector2(width, 1.8f));
    }

    private static void StyleProfileRow(GameObject row)
    {
        var parent = (RectTransform)row.transform;
        for (int i = 0; i < ProfileFields.Length; i++)
        {
            TMP_Text cell = Find(parent, ProfileFields[i] + "Text")?.GetComponent<TMP_Text>();
            // ParentsViewingScene may still use the original six-column row template.
            if (cell == null && ProfileFields[i] == "Subject")
            {
                TMP_Text source = Find(parent, "ActivityText")?.GetComponent<TMP_Text>();
                if (source != null)
                {
                    cell = Instantiate(source, parent);
                    cell.gameObject.name = "SubjectText";
                }
            }
            if (cell == null) continue;
            RectTransform rect = cell.rectTransform;
            rect.anchorMin = new Vector2(ProfileColumns[i], 0f);
            rect.anchorMax = new Vector2(ProfileColumns[i + 1], 1f);
            rect.offsetMin = new Vector2(4f, 3f);
            rect.offsetMax = new Vector2(-4f, -3f);
            FitProfileCell(cell, false);
        }
        var separator = AddProfileLine(parent, "ProfileRowDivider", Vector2.zero, Vector2.zero);
        separator.anchorMin = new Vector2(0f, 0f);
        separator.anchorMax = new Vector2(1f, 0f);
        separator.anchoredPosition = new Vector2(0f, 0f);
        separator.sizeDelta = new Vector2(0f, 1f);
    }

    private static TMP_FontAsset profileTableFont;

    private static void FitProfileCell(TMP_Text text, bool isHeader)
    {
        ApplyTableTextStyle(text, isHeader);
        text.alignment = TextAlignmentOptions.Center;
        text.enableAutoSizing = true;
        text.fontSizeMax = isHeader ? 19f : 21f;
        text.fontSizeMin = 10f;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.margin = Vector4.zero;
        text.SetAllDirty();
    }

    private void StyleGradeValues()
    {
        var generalAverage = gradesPanel.transform.Find("GeneralAverageText")?.GetComponent<TMP_Text>();
        if (generalAverage != null)
            ApplyTableTextStyle(generalAverage, false);

        var values = gradesPanel.transform.Find("GradeValues");
        if (values == null) return;

        foreach (var text in values.GetComponentsInChildren<TMP_Text>(true))
        {
            if (!text.name.EndsWith("RemarksText", StringComparison.Ordinal))
                ApplyTableTextStyle(text, false);
        }
    }

    internal static void ApplyTableTextStyle(TMP_Text text, bool isHeader)
    {
        // Use the clean, unoutlined font material, not the original decorative preset.
        if (profileTableFont == null)
            profileTableFont = Resources.Load<TMP_FontAsset>("Fonts & Materials/Roboto-Bold SDF");
        if (profileTableFont == null)
            profileTableFont = TMP_Settings.defaultFontAsset;
        if (profileTableFont != null)
        {
            text.font = profileTableFont;
            text.fontSharedMaterial = profileTableFont.material;
        }

        text.enableVertexGradient = false;
        text.color = isHeader ? new Color32(93, 43, 17, 255) : new Color32(101, 55, 27, 255);
        text.fontStyle = FontStyles.Normal;
    }

    private static RectTransform AddProfileLine(RectTransform parent, string name, Vector2 position, Vector2 size)
    {
        var line = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rect = (RectTransform)line.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.localPosition = position;
        rect.sizeDelta = size;
        var image = line.GetComponent<Image>();
        image.color = ProfileDivider;
        image.raycastTarget = false;
        return rect;
    }
    private static void FillRow(GameObject row, string activityName, string attempts,
        string time, int highest, int lowest)
    {
        string subject = GetProfileSubject(activityName);
        SetText(row, "SubjectText", subject);
        SetText(row, "ActivityText", GetProfileActivityTitle(activityName, subject));
        SetText(row, "LevelText", GetLevel(activityName));
        SetText(row, "AttemptsText", attempts);
        SetText(row, "TimeUsedText", time);
        SetText(row, "HighestScoreText", highest.ToString());
        SetText(row, "LowestScoreText", lowest.ToString());
    }

    private static string GetProfileSubject(string activityName)
    {
        foreach (string subject in ScoreSubjectFilter.Subjects)
            if (subject != "All Subjects" && ScoreSubjectFilter.Matches(activityName, subject))
                return subject;
        return "Unknown";
    }

    private static string GetProfileActivityTitle(string activityName, string subject)
    {
        string title = StudentActivityLabels.EnglishTitle(activityName)
            ?? StudentActivityLabels.ScienceTitle(activityName)
            ?? StudentActivityLabels.MathTitle(activityName);
        if (title != null) return title;

        // Keep unmapped activities identifiable without repeating their subject or level.
        string name = activityName ?? string.Empty;
        if (subject != "Unknown" && name.TrimStart().StartsWith(subject, StringComparison.OrdinalIgnoreCase))
            name = name.TrimStart().Substring(subject.Length).Trim(' ', '_', '-');
        name = System.Text.RegularExpressions.Regex.Replace(name,
            @"[\s_-]*Level[\s_-]*\d+\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        name = System.Text.RegularExpressions.Regex.Replace(name, @"(?i)\bGame[\s_-]*(\d+)", "Game $1");
        return string.IsNullOrWhiteSpace(name) ? "Unknown Activity" : FormatActivityName(name);
    }

    private static void ClearRows(Transform content)
    {
        if (content == null) return;
        for (int i = content.childCount - 1; i >= 0; i--)
            if (content.GetChild(i).name == "StudentActivityRow_Generated")
            {
                content.GetChild(i).gameObject.SetActive(false);
                Destroy(content.GetChild(i).gameObject);
            }
    }

    private static void SetText(GameObject row, string name, string value)
    {
        TMP_Text text = Find(row.transform, name)?.GetComponent<TMP_Text>();
        if (text != null) text.text = value;
    }

    private static string GetStudentName(DocumentSnapshot profile)
    {
        string name = GetDocumentText(profile, "name");
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return string.Join(" ", new[] { GetDocumentText(profile, "firstName"),
            GetDocumentText(profile, "middleName"), GetDocumentText(profile, "lastName") }).Trim();
    }

    private static string GetDocumentText(DocumentSnapshot document, string field)
    {
        if (!document.ContainsField(field)) return string.Empty;
        return document.GetValue<object>(field)?.ToString().Trim() ?? string.Empty;
    }

    private static string GetText(Dictionary<string, object> data, string field, string fallback)
    {
        if (!data.TryGetValue(field, out object value) || value == null) return fallback;
        string text = value.ToString().Trim();
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }

    private static int GetInt(Dictionary<string, object> data, string field)
    {
        return data.TryGetValue(field, out object value) && value != null &&
            int.TryParse(value.ToString(), out int result) ? result : 0;
    }

    private static DateTime GetDate(Dictionary<string, object> data, string field)
    {
        return data.TryGetValue(field, out object value) && value is Timestamp timestamp
            ? timestamp.ToDateTime() : DateTime.MinValue;
    }

    private static string FormatTime(int value)
    {
        int seconds = Mathf.Max(0, value);
        return seconds >= 60 ? seconds / 60 + "m " + seconds % 60 + "s" : seconds + "s";
    }

    private static string GetLevel(string name)
    {
        return StudentActivityLabels.Level(name);
    }

    private static string GetActivityName(string name)
    {
        string englishTitle = StudentActivityLabels.EnglishTitle(name);
        if (englishTitle != null) return englishTitle;
        string scienceTitle = StudentActivityLabels.ScienceTitle(name);
        if (scienceTitle != null) return scienceTitle;
        string mathTitle = StudentActivityLabels.MathTitle(name);
        if (mathTitle != null) return mathTitle;
        int levelMarker = name.LastIndexOf("Level", StringComparison.OrdinalIgnoreCase);
        string activity = levelMarker < 0 ? name : name.Substring(0, levelMarker);
        return FormatActivityName(activity.Replace("Game", " Game ").Trim());
    }

    private static string FormatActivityName(string name)
    {
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) text.Append(' ');
            text.Append(name[i]);
        }
        return text.ToString().Trim();
    }

    private static Transform Find(Transform parent, string name)
    {
        if (parent == null) return null;
        if (parent.name == name) return parent;
        for (int i = 0; i < parent.childCount; i++)
        {
            Transform found = Find(parent.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }

    private sealed class ActivityRecord
    {
        public string Name;
        public int Score;
        public int Seconds;
        public DateTime CompletedAt;
    }

    private sealed class ActivitySummary
    {
        public readonly string Name;
        public int Attempts { get; private set; }
        public int TotalSeconds { get; private set; }
        public int Highest { get; private set; }
        public int Lowest { get; private set; } = 100;

        public ActivitySummary(string name) { Name = name; }

        public void Add(ActivityRecord record)
        {
            Attempts++;
            TotalSeconds += Mathf.Max(0, record.Seconds);
            Highest = Mathf.Max(Highest, record.Score);
            Lowest = Mathf.Min(Lowest, record.Score);
        }
    }
}
