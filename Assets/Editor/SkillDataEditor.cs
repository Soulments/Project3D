using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// SkillData 인스펙터 — 판정 방식에 필요한 값만 보여주고, 계산된 데미지·타격 시점·검사 결과를 함께 표시한다
/// 던전 씬이 열려 있으면 Scene 뷰의 플레이어 위치에 판정 범위를 그린다
/// </summary>
[CustomEditor(typeof(SkillData))]
public class SkillDataEditor : Editor
{
    private static readonly string[] ComboOptions = { "없음", "스킬 1 다음", "스킬 2 다음", "스킬 3 다음" };
    private static readonly Color RangeColor = new Color(0.4f, 0.8f, 1f);
    private static readonly Color ComboColor = new Color(1f, 0.8f, 0.2f);

    private const float NameColumnWidth = 140f;
    private const float CellWidth = 52f;

    private AnimatorController _controller;
    private CharacterStatData _playerStat;
    private List<SkillData> _allSkills;

    void OnEnable()
    {
        _controller = FindAsset<AnimatorController>("PlayerAnimator");
        _playerStat = FindAsset<CharacterStatData>("Player_Stat");
        _allSkills = AssetDatabase.FindAssets($"t:{nameof(SkillData)}")
            .Select(AssetDatabase.GUIDToAssetPath)
            .OrderBy(path => path)
            .Select(AssetDatabase.LoadAssetAtPath<SkillData>)
            .ToList();
        SceneView.duringSceneGui += DrawRange;
    }

    void OnDisable()
    {
        SceneView.duringSceneGui -= DrawRange;
        SceneView.RepaintAll();
    }

    public override void OnInspectorGUI()
    {
        var data = (SkillData)target;
        serializedObject.Update();

        Field("animatorTrigger", "Animator 트리거");
        Field("hitShape", "판정 방식");
        Field("damageMultiplier", "데미지 배율");
        Field("cooldown", "쿨타임 (초)");
        Field("castTimeout", "입력 잠금 최대 (초)");

        bool area = data.hitShape == SkillHitShape.Area;
        if (area)
        {
            Field("radius", "반경 (m)");
            Field("forwardOffset", "앞으로 이동 (m)");
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("콤보", EditorStyles.boldLabel);
        SerializedProperty comboFrom = serializedObject.FindProperty("comboFromSkill");
        comboFrom.intValue = EditorGUILayout.Popup("선행 스킬", comboFrom.intValue, ComboOptions);
        if (comboFrom.intValue > 0)
        {
            Field("comboDamageMultiplier", "데미지 배율");
            if (area)
            {
                Field("comboRadiusMultiplier", "범위 배율");
                Field("comboStunSeconds", "기절 (초)");
            }
        }

        if (serializedObject.ApplyModifiedProperties()) SceneView.RepaintAll();

        DrawPreview(data);
        DrawIssues(data);
        DrawComparison(data);
    }

    private void Field(string property, string label)
        => EditorGUILayout.PropertyField(serializedObject.FindProperty(property), new GUIContent(label));

    private void DrawPreview(SkillData data)
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("계산 결과", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            if (_playerStat != null)
            {
                float damage = Damage(data);
                EditorGUILayout.LabelField("데미지", $"{damage:0.##}  (공격력 {_playerStat.attackPower:0.##})");
                if (data.comboFromSkill > 0)
                    EditorGUILayout.LabelField("콤보 데미지", $"{damage * data.comboDamageMultiplier:0.##}");
                if (data.cooldown > 0f)
                    EditorGUILayout.LabelField("쿨타임당 데미지", $"{damage / data.cooldown:0.0} /초 (대상 1명)");
            }

            if (SkillDataValidator.TryGetTiming(_controller, data.animatorTrigger, out var timing))
            {
                EditorGUILayout.LabelField("클립", timing.Clip.name);
                EditorGUILayout.LabelField("타격 시점",
                    timing.ImpactSeconds >= 0f ? $"{timing.ImpactSeconds:0.00} 초" : "이벤트 없음");
            }
        }
    }

    private void DrawIssues(SkillData data)
    {
        List<SkillDataValidator.Issue> issues = SkillDataValidator.Validate(data, _controller);
        if (issues.Count == 0)
        {
            EditorGUILayout.HelpBox("검사 통과", MessageType.Info);
            return;
        }

        foreach (SkillDataValidator.Issue issue in issues)
            EditorGUILayout.HelpBox(issue.Message, issue.Type);
    }

    /// <summary>모든 스킬을 나란히 비교 — 이름을 누르면 그 에셋으로 이동한다</summary>
    private void DrawComparison(SkillData selected)
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("스킬 비교", EditorStyles.boldLabel);
        Row("스킬", "데미지", "쿨타임", "/초", "문제", EditorStyles.miniBoldLabel);

        foreach (SkillData skill in _allSkills)
        {
            if (skill == null) continue;
            float damage = Damage(skill);
            int issues = SkillDataValidator.Validate(skill, _controller).Count;

            using (new EditorGUILayout.HorizontalScope())
            {
                GUIStyle style = skill == selected ? EditorStyles.boldLabel : EditorStyles.linkLabel;
                // 링크 모양과 굵은 글씨의 폭이 달라 열이 어긋나지 않게 폭을 고정한다
                if (GUILayout.Button(skill.name, style, GUILayout.Width(NameColumnWidth)))
                    Selection.activeObject = skill;
                Cell($"{damage:0.##}");
                Cell($"{skill.cooldown:0.##}");
                Cell(skill.cooldown > 0f ? $"{damage / skill.cooldown:0.0}" : "-");
                Cell(issues == 0 ? "-" : issues.ToString());
            }
        }
    }

    private static void Row(string name, string a, string b, string c, string d, GUIStyle style)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label(name, style, GUILayout.Width(NameColumnWidth));
            foreach (string cell in new[] { a, b, c, d })
                GUILayout.Label(cell, style, GUILayout.Width(CellWidth));
        }
    }

    private static void Cell(string text)
        => GUILayout.Label(text, GUILayout.Width(CellWidth));

    private float Damage(SkillData data)
        => _playerStat != null ? _playerStat.attackPower * data.damageMultiplier : 0f;

    /// <summary>열린 씬의 플레이어를 기준으로 판정 범위를 그린다 (파랑: 기본, 노랑: 콤보)</summary>
    private void DrawRange(SceneView view)
    {
        var data = (SkillData)target;
        if (data == null || data.hitShape != SkillHitShape.Area) return;

        SkillHandler player = FindFirstObjectByType<SkillHandler>();
        if (player == null) return;

        Transform owner = player.transform;
        Vector3 center = owner.position + owner.forward * data.forwardOffset + Vector3.up * 0.05f;

        Handles.color = RangeColor;
        Handles.DrawWireDisc(center, Vector3.up, data.radius, 3f);
        Handles.Label(center + owner.forward * data.radius, $"{data.radius:0.##} m");

        if (data.comboFromSkill > 0 && data.comboRadiusMultiplier != 1f)
        {
            float comboRadius = data.radius * data.comboRadiusMultiplier;
            Handles.color = ComboColor;
            Handles.DrawWireDisc(center, Vector3.up, comboRadius, 3f);
            Handles.Label(center + owner.forward * comboRadius, $"콤보 {comboRadius:0.##} m");
        }
    }

    private static T FindAsset<T>(string name) where T : Object
        => AssetDatabase.FindAssets($"{name} t:{typeof(T).Name}")
            .Select(AssetDatabase.GUIDToAssetPath)
            .Select(AssetDatabase.LoadAssetAtPath<T>)
            .FirstOrDefault(asset => asset != null && asset.name == name);
}
