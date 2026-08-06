using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Judink.AnimationEditTool.Editor
{
    public sealed class HumanoidPoseKeyEditorWindow : EditorWindow
    {
        private static readonly string[] RootProperties =
        {
            "RootT.x", "RootT.y", "RootT.z",
            "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w"
        };

        [SerializeField] private Animator targetAnimator;
        [SerializeField] private AnimationClip clip;
        [SerializeField] private HumanBodyBones selectedBone = HumanBodyBones.LeftUpperLeg;
        [SerializeField] private int currentFrame;
        [SerializeField] private bool autoSample = true;

        private readonly List<HumanBodyBones> availableBones = new();
        private readonly List<string> availableBoneLabels = new();
        private readonly Dictionary<HumanBodyBones, List<int>> boneKeyFrames = new();
        private readonly List<int> summaryKeyFrames = new();
        private HumanPoseHandler poseHandler;
        private HumanPose humanPose;
        private Animator trackedAnimator;
        private bool trackedAnimatorWasEnabled;
        private Vector2 scroll;
        private Vector2 timelineScroll;
        private string statusMessage;
        private MessageType statusType = MessageType.Info;
        private bool isPlaying;
        private bool loopPlayback = true;
        private bool showKeyedBonesOnly = true;
        private string boneSearch = string.Empty;
        private double lastPlaybackEditorTime;
        private float playbackTime;
        private AnimationClip cachedKeyClip;

        [MenuItem("Window/Animation/Humanoid Pose Editor")]
        public static void Open()
        {
            var window = GetWindow<HumanoidPoseKeyEditorWindow>("Humanoid Pose Editor");
            window.minSize = new Vector2(430f, 590f);
            window.TryAutoBind();
            window.Show();
        }

        private bool HasValidTarget => targetAnimator != null
                                       && targetAnimator.avatar != null
                                       && targetAnimator.avatar.isValid
                                       && targetAnimator.avatar.isHuman;

        private float FrameRate => clip != null && clip.frameRate > 0f ? clip.frameRate : 60f;

        private int LastFrame => clip != null
            ? Mathf.Max(0, Mathf.RoundToInt(clip.length * FrameRate))
            : 0;

        private float CurrentTime => Mathf.Clamp(currentFrame / FrameRate, 0f, clip != null ? clip.length : 0f);

        private void OnEnable()
        {
            TryAutoBind();
            RebuildKeyCache();
        }

        private void OnDisable()
        {
            StopPlayback(false);
            ReleaseTrackedAnimator();
        }

        private void OnSelectionChange()
        {
            if (targetAnimator == null)
            {
                TryAutoBind();
            }
            Repaint();
        }

        private void OnGUI()
        {
            HandleKeyboardShortcuts();

            var timelineHeight = Mathf.Clamp(position.height * 0.42f, 235f, 360f);
            var mainRect = new Rect(0f, 0f, position.width, position.height - timelineHeight);
            var timelineRect = new Rect(0f, mainRect.yMax, position.width, timelineHeight);

            GUILayout.BeginArea(mainRect);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("Humanoid Pose Editor", EditorStyles.boldLabel);
            EditorGUILayout.Space(4f);

            DrawTargetSection();
            EditorGUILayout.Space(8f);
            DrawBoneSection();
            EditorGUILayout.Space(8f);
            DrawKeySection();
            EditorGUILayout.Space(8f);
            DrawClipSafetySection();

            if (!string.IsNullOrEmpty(statusMessage))
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.HelpBox(statusMessage, statusType);
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();

            DrawDopeSheet(timelineRect);
        }

        private void DrawTargetSection()
        {
            EditorGUILayout.LabelField("Target", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var nextAnimator = (Animator)EditorGUILayout.ObjectField(
                "Animator",
                targetAnimator,
                typeof(Animator),
                true);
            if (EditorGUI.EndChangeCheck())
            {
                BindTarget(nextAnimator);
            }

            EditorGUI.BeginChangeCheck();
            var nextClip = (AnimationClip)EditorGUILayout.ObjectField(
                "Editable Clip",
                clip,
                typeof(AnimationClip),
                false);
            if (EditorGUI.EndChangeCheck())
            {
                StopPlayback(false);
                clip = nextClip;
                currentFrame = Mathf.Clamp(currentFrame, 0, LastFrame);
                RebuildKeyCache();
                if (autoSample)
                {
                    SampleCurrentFrame();
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Use Selection"))
                {
                    BindTarget(FindAnimatorFromSelection());
                }
            }

            if (targetAnimator != null && !HasValidTarget)
            {
                EditorGUILayout.HelpBox(
                    "The target Animator needs a valid Humanoid Avatar.",
                    MessageType.Error);
            }

        }

        private void DrawDopeSheet(Rect area)
        {
            GUI.Box(area, GUIContent.none, EditorStyles.helpBox);
            GUI.BeginGroup(area);

            const float firstToolbarHeight = 29f;
            const float secondToolbarHeight = 27f;
            const float rulerHeight = 23f;
            const float labelWidth = 168f;
            const float rowHeight = 21f;

            var localWidth = area.width;
            var controlsRect = new Rect(4f, 3f, localWidth - 8f, firstToolbarHeight - 4f);
            DrawPlaybackToolbar(controlsRect);

            var filtersRect = new Rect(4f, firstToolbarHeight, localWidth - 8f, secondToolbarHeight);
            DrawTimelineFilters(filtersRect);

            var rulerRect = new Rect(
                4f,
                firstToolbarHeight + secondToolbarHeight,
                localWidth - 8f,
                rulerHeight);
            DrawFrameRuler(rulerRect, labelWidth);

            var tracksRect = new Rect(
                4f,
                rulerRect.yMax,
                localWidth - 8f,
                Mathf.Max(10f, area.height - rulerRect.yMax - 4f));
            var rows = BuildVisibleTrackRows();
            var contentHeight = Mathf.Max(tracksRect.height, rows.Count * rowHeight + 2f);
            var contentRect = new Rect(0f, 0f, tracksRect.width - 16f, contentHeight);
            timelineScroll = GUI.BeginScrollView(tracksRect, timelineScroll, contentRect, false, true);
            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                DrawTrackRow(
                    new Rect(0f, rowIndex * rowHeight, contentRect.width, rowHeight),
                    rows[rowIndex],
                    labelWidth,
                    rowIndex);
            }
            GUI.EndScrollView();

            GUI.EndGroup();
        }

        private void DrawPlaybackToolbar(Rect rect)
        {
            EditorGUI.DrawRect(rect, new Color(0.13f, 0.13f, 0.13f, 1f));
            var x = rect.x + 2f;
            const float buttonWidth = 29f;

            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon("Animation.FirstKey", "|<", "First frame"), EditorStyles.toolbarButton))
            {
                StopPlayback(false);
                SetFrame(0);
            }
            x += buttonWidth;
            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon("Animation.PrevKey", "<K", "Previous key"), EditorStyles.toolbarButton))
            {
                StopPlayback(false);
                JumpToKey(-1);
            }
            x += buttonWidth;
            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon("Animation.PrevKey", "<", "Previous frame"), EditorStyles.toolbarButton))
            {
                StopPlayback(false);
                SetFrame(currentFrame - 1);
            }
            x += buttonWidth + 3f;
            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon(isPlaying ? "PauseButton" : "PlayButton",
                        isPlaying ? "II" : ">",
                        isPlaying ? "Pause" : "Play"), EditorStyles.toolbarButton))
            {
                TogglePlayback();
            }
            x += buttonWidth;
            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon("PreMatQuad", "[]", "Stop and return to frame 0"),
                    EditorStyles.toolbarButton))
            {
                StopPlayback(true);
            }
            x += buttonWidth + 3f;
            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon("Animation.NextKey", ">", "Next frame"), EditorStyles.toolbarButton))
            {
                StopPlayback(false);
                SetFrame(currentFrame + 1);
            }
            x += buttonWidth;
            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon("Animation.NextKey", "K>", "Next key"), EditorStyles.toolbarButton))
            {
                StopPlayback(false);
                JumpToKey(1);
            }
            x += buttonWidth;
            if (GUI.Button(new Rect(x, rect.y + 1f, buttonWidth, rect.height - 2f),
                    GetIcon("Animation.LastKey", ">|", "Last frame"), EditorStyles.toolbarButton))
            {
                StopPlayback(false);
                SetFrame(LastFrame);
            }
            x += buttonWidth + 8f;

            var frameRect = new Rect(x, rect.y + 2f, Mathf.Max(72f, rect.xMax - x - 4f), rect.height - 4f);
            GUI.Label(
                frameRect,
                "Frame " + currentFrame + " / " + LastFrame
                + "    " + CurrentTime.ToString("0.000") + "s",
                EditorStyles.miniLabel);
        }

        private void DrawTimelineFilters(Rect rect)
        {
            EditorGUI.DrawRect(rect, new Color(0.16f, 0.16f, 0.16f, 1f));
            var loopRect = new Rect(rect.x + 3f, rect.y + 3f, 52f, rect.height - 5f);
            loopPlayback = GUI.Toggle(loopRect, loopPlayback, "Loop", EditorStyles.toolbarButton);
            var autoRect = new Rect(loopRect.xMax + 3f, loopRect.y, 58f, loopRect.height);
            autoSample = GUI.Toggle(autoRect, autoSample, "Sample", EditorStyles.toolbarButton);
            var keyedRect = new Rect(autoRect.xMax + 3f, autoRect.y, 78f, autoRect.height);
            showKeyedBonesOnly = GUI.Toggle(
                keyedRect,
                showKeyedBonesOnly,
                "Keyed only",
                EditorStyles.toolbarButton);
            var searchRect = new Rect(
                keyedRect.xMax + 6f,
                rect.y + 3f,
                Mathf.Max(60f, rect.xMax - keyedRect.xMax - 9f),
                rect.height - 6f);
            boneSearch = GUI.TextField(searchRect, boneSearch ?? string.Empty, EditorStyles.toolbarSearchField);
        }

        private void DrawFrameRuler(Rect rect, float labelWidth)
        {
            EditorGUI.DrawRect(rect, new Color(0.105f, 0.105f, 0.105f, 1f));
            GUI.Label(new Rect(rect.x + 5f, rect.y + 2f, labelWidth - 8f, rect.height - 2f),
                "Bone / Channel", EditorStyles.miniBoldLabel);

            var timelineRect = new Rect(rect.x + labelWidth, rect.y, rect.width - labelWidth - 3f, rect.height);
            DrawTimelineTicks(timelineRect, rect.yMax, true);
            DrawPlayhead(timelineRect, rect.y, rect.height);
            HandleTimelineScrub(timelineRect, null);
        }

        private List<BoneTrackRow> BuildVisibleTrackRows()
        {
            if (cachedKeyClip != clip)
            {
                RebuildKeyCache();
            }

            var rows = new List<BoneTrackRow>
            {
                new(null, "Summary", summaryKeyFrames)
            };
            var search = (boneSearch ?? string.Empty).Trim();
            for (var i = 0; i < availableBones.Count; i++)
            {
                var bone = availableBones[i];
                boneKeyFrames.TryGetValue(bone, out var keys);
                keys ??= new List<int>();
                if (showKeyedBonesOnly && keys.Count == 0 && bone != selectedBone)
                {
                    continue;
                }

                var label = availableBoneLabels[i];
                if (search.Length > 0
                    && label.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                rows.Add(new BoneTrackRow(bone, label, keys));
            }
            return rows;
        }

        private void DrawTrackRow(
            Rect rowRect,
            BoneTrackRow row,
            float labelWidth,
            int rowIndex)
        {
            var selected = row.Bone.HasValue && row.Bone.Value == selectedBone;
            var background = selected
                ? new Color(0.23f, 0.31f, 0.40f, 1f)
                : rowIndex % 2 == 0
                    ? new Color(0.16f, 0.16f, 0.16f, 1f)
                    : new Color(0.135f, 0.135f, 0.135f, 1f);
            EditorGUI.DrawRect(rowRect, background);

            var labelRect = new Rect(rowRect.x + 3f, rowRect.y, labelWidth - 5f, rowRect.height);
            var label = row.Label + (row.Keys.Count > 0 ? "  (" + row.Keys.Count + ")" : string.Empty);
            GUI.Label(labelRect, label, selected ? EditorStyles.whiteMiniLabel : EditorStyles.miniLabel);

            var timelineRect = new Rect(
                rowRect.x + labelWidth,
                rowRect.y,
                rowRect.width - labelWidth - 3f,
                rowRect.height);
            DrawTimelineTicks(timelineRect, rowRect.yMax, false);
            DrawPlayhead(timelineRect, rowRect.y, rowRect.height);

            for (var keyIndex = 0; keyIndex < row.Keys.Count; keyIndex++)
            {
                var keyFrame = row.Keys[keyIndex];
                var keyX = FrameToX(keyFrame, timelineRect);
                DrawKeyDiamond(
                    new Vector2(keyX, rowRect.center.y),
                    keyFrame == currentFrame
                        ? new Color(1f, 0.72f, 0.18f, 1f)
                        : new Color(0.86f, 0.86f, 0.86f, 1f));
            }

            HandleTimelineScrub(timelineRect, row.Bone);
        }

        private void DrawTimelineTicks(Rect timelineRect, float lineBottom, bool showLabels)
        {
            if (LastFrame <= 0 || timelineRect.width <= 0f)
            {
                return;
            }

            var pixelsPerFrame = timelineRect.width / LastFrame;
            var tickStep = ChooseTickStep(pixelsPerFrame);
            for (var frame = 0; frame <= LastFrame; frame += tickStep)
            {
                var x = FrameToX(frame, timelineRect);
                EditorGUI.DrawRect(
                    new Rect(x, timelineRect.y, 1f, Mathf.Max(1f, lineBottom - timelineRect.y)),
                    showLabels
                        ? new Color(0.38f, 0.38f, 0.38f, 1f)
                        : new Color(0.24f, 0.24f, 0.24f, 1f));
                if (showLabels)
                {
                    GUI.Label(
                        new Rect(x + 3f, timelineRect.y + 1f, 42f, timelineRect.height - 1f),
                        frame.ToString(),
                        EditorStyles.miniLabel);
                }
            }
        }

        private void DrawPlayhead(Rect timelineRect, float y, float height)
        {
            var x = FrameToX(currentFrame, timelineRect);
            EditorGUI.DrawRect(new Rect(x - 1f, y, 2f, height), new Color(0.95f, 0.25f, 0.2f, 1f));
        }

        private static void DrawKeyDiamond(Vector2 center, Color color)
        {
            const float radius = 4.5f;
            Handles.BeginGUI();
            var previousColor = Handles.color;
            Handles.color = color;
            Handles.DrawAAConvexPolygon(
                new Vector3(center.x, center.y - radius),
                new Vector3(center.x + radius, center.y),
                new Vector3(center.x, center.y + radius),
                new Vector3(center.x - radius, center.y));
            Handles.color = previousColor;
            Handles.EndGUI();
        }

        private void HandleTimelineScrub(Rect timelineRect, HumanBodyBones? bone)
        {
            var currentEvent = Event.current;
            if ((currentEvent.type != EventType.MouseDown && currentEvent.type != EventType.MouseDrag)
                || currentEvent.button != 0
                || !timelineRect.Contains(currentEvent.mousePosition))
            {
                return;
            }

            StopPlayback(false);
            if (bone.HasValue)
            {
                selectedBone = bone.Value;
            }
            var normalized = Mathf.InverseLerp(timelineRect.xMin, timelineRect.xMax, currentEvent.mousePosition.x);
            SetFrame(Mathf.RoundToInt(normalized * LastFrame));
            currentEvent.Use();
        }

        private static int ChooseTickStep(float pixelsPerFrame)
        {
            var candidates = new[] { 1, 2, 5, 10, 15, 30, 60, 120, 240 };
            for (var i = 0; i < candidates.Length; i++)
            {
                if (pixelsPerFrame * candidates[i] >= 42f)
                {
                    return candidates[i];
                }
            }
            return candidates[candidates.Length - 1];
        }

        private float FrameToX(int frame, Rect timelineRect)
        {
            return Mathf.Lerp(
                timelineRect.xMin,
                timelineRect.xMax,
                LastFrame > 0 ? Mathf.Clamp01(frame / (float)LastFrame) : 0f);
        }

        private static GUIContent GetIcon(string iconName, string fallback, string tooltip)
        {
            var content = EditorGUIUtility.IconContent(iconName);
            if (content.image == null)
            {
                content.text = fallback;
            }
            content.tooltip = tooltip;
            return content;
        }

        private readonly struct BoneTrackRow
        {
            public BoneTrackRow(HumanBodyBones? bone, string label, List<int> keys)
            {
                Bone = bone;
                Label = label;
                Keys = keys;
            }

            public HumanBodyBones? Bone { get; }
            public string Label { get; }
            public List<int> Keys { get; }
        }

        private void DrawBoneSection()
        {
            EditorGUILayout.LabelField("Pose", EditorStyles.boldLabel);
            if (!HasValidTarget || availableBones.Count == 0)
            {
                EditorGUILayout.HelpBox("Choose a Humanoid Animator first.", MessageType.Info);
                return;
            }

            var selectedIndex = Mathf.Max(0, availableBones.IndexOf(selectedBone));
            EditorGUI.BeginChangeCheck();
            selectedIndex = EditorGUILayout.Popup(
                "Humanoid Bone",
                selectedIndex,
                availableBoneLabels.ToArray());
            if (EditorGUI.EndChangeCheck())
            {
                selectedBone = availableBones[selectedIndex];
            }

            var bone = targetAnimator.GetBoneTransform(selectedBone);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Select Bone In Scene"))
                {
                    Selection.activeTransform = bone;
                    Tools.current = Tool.Rotate;
                    SceneView.lastActiveSceneView?.FrameSelected();
                }
                if (GUILayout.Button("Resample Pose"))
                {
                    SampleCurrentFrame();
                }
            }

            if (bone == null)
            {
                return;
            }

            EditorGUI.BeginChangeCheck();
            var nextEuler = EditorGUILayout.Vector3Field(
                "Bone Local Euler",
                NormalizeEuler(bone.localEulerAngles));
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(bone, "Edit Humanoid bone pose");
                bone.localRotation = Quaternion.Euler(nextEuler);
                EditorUtility.SetDirty(bone);
                SceneView.RepaintAll();
            }

            EditorGUILayout.HelpBox(
                "Select the bone, use the Scene View Rotate tool, then insert a key. "
                + "Sampling another frame discards unkeyed pose edits.",
                MessageType.None);
        }

        private void DrawKeySection()
        {
            EditorGUILayout.LabelField("Keyframes", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(!CanWriteClip(out _)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Key Selected Bone"))
                    {
                        InsertSelectedBoneKey();
                    }
                    if (GUILayout.Button("Key Full Pose"))
                    {
                        InsertFullPoseKey();
                    }
                }

                if (GUILayout.Button("Key Selected Bone At Loop Start + End"))
                {
                    InsertSelectedBoneLoopKeys();
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Delete Selected Bone Key"))
                    {
                        DeleteSelectedBoneKey();
                    }
                    if (GUILayout.Button("Delete Full Pose Key"))
                    {
                        DeleteFullPoseKey();
                    }
                }
            }

            if (!CanWriteClip(out var reason) && clip != null)
            {
                EditorGUILayout.HelpBox(reason, MessageType.Warning);
            }
        }

        private void DrawClipSafetySection()
        {
            EditorGUILayout.LabelField("Clip Safety", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(clip == null))
            {
                if (GUILayout.Button("Create Editable Copy"))
                {
                    DuplicateClip();
                }
            }

            EditorGUILayout.LabelField(
                "Asset",
                clip != null ? AssetDatabase.GetAssetPath(clip) : "None",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void TryAutoBind()
        {
            if (targetAnimator == null)
            {
                var selected = FindAnimatorFromSelection();
                if (selected != null)
                {
                    BindTarget(selected);
                }
            }
        }

        private static Animator FindAnimatorFromSelection()
        {
            return Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponentInParent<Animator>(true)
                : null;
        }

        private void BindTarget(Animator nextAnimator)
        {
            StopPlayback(false);
            if (trackedAnimator == nextAnimator && poseHandler != null)
            {
                targetAnimator = nextAnimator;
                RebuildBoneList();
                return;
            }

            ReleaseTrackedAnimator();
            targetAnimator = nextAnimator;
            if (!HasValidTarget)
            {
                RebuildBoneList();
                return;
            }

            trackedAnimator = targetAnimator;
            trackedAnimatorWasEnabled = trackedAnimator.enabled;
            trackedAnimator.enabled = false;
            poseHandler = new HumanPoseHandler(trackedAnimator.avatar, trackedAnimator.transform);
            humanPose = new HumanPose();
            RebuildBoneList();
            if (autoSample && clip != null)
            {
                SampleCurrentFrame();
            }
        }

        private void ReleaseTrackedAnimator()
        {
            poseHandler?.Dispose();
            poseHandler = null;
            if (trackedAnimator != null)
            {
                trackedAnimator.enabled = trackedAnimatorWasEnabled;
            }
            trackedAnimator = null;
        }

        private void RebuildBoneList()
        {
            availableBones.Clear();
            availableBoneLabels.Clear();
            if (!HasValidTarget)
            {
                return;
            }

            for (var value = 0; value < (int)HumanBodyBones.LastBone; value++)
            {
                var bone = (HumanBodyBones)value;
                if (targetAnimator.GetBoneTransform(bone) == null)
                {
                    continue;
                }
                availableBones.Add(bone);
                availableBoneLabels.Add(ObjectNames.NicifyVariableName(bone.ToString()));
            }

            if (!availableBones.Contains(selectedBone) && availableBones.Count > 0)
            {
                selectedBone = availableBones[0];
            }
            RebuildKeyCache();
        }

        private void RebuildKeyCache()
        {
            cachedKeyClip = clip;
            summaryKeyFrames.Clear();
            boneKeyFrames.Clear();
            if (clip == null)
            {
                return;
            }

            var summary = new HashSet<int>();
            var bindings = AnimationUtility.GetCurveBindings(clip);
            for (var bindingIndex = 0; bindingIndex < bindings.Length; bindingIndex++)
            {
                var curve = AnimationUtility.GetEditorCurve(clip, bindings[bindingIndex]);
                if (curve == null)
                {
                    continue;
                }
                for (var keyIndex = 0; keyIndex < curve.length; keyIndex++)
                {
                    summary.Add(Mathf.Clamp(
                        Mathf.RoundToInt(curve.keys[keyIndex].time * FrameRate),
                        0,
                        LastFrame));
                }
            }
            summaryKeyFrames.AddRange(summary.OrderBy(frame => frame));

            for (var boneIndex = 0; boneIndex < availableBones.Count; boneIndex++)
            {
                var bone = availableBones[boneIndex];
                var frames = new HashSet<int>();
                foreach (var muscleIndex in GetMuscleIndices(bone))
                {
                    AddCurveFrames(HumanTrait.MuscleName[muscleIndex], frames);
                }
                if (bone == HumanBodyBones.Hips)
                {
                    for (var propertyIndex = 0; propertyIndex < RootProperties.Length; propertyIndex++)
                    {
                        AddCurveFrames(RootProperties[propertyIndex], frames);
                    }
                }
                boneKeyFrames[bone] = frames.OrderBy(frame => frame).ToList();
            }
        }

        private void AddCurveFrames(string propertyName, HashSet<int> frames)
        {
            var binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName);
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null)
            {
                return;
            }
            for (var keyIndex = 0; keyIndex < curve.length; keyIndex++)
            {
                frames.Add(Mathf.Clamp(
                    Mathf.RoundToInt(curve.keys[keyIndex].time * FrameRate),
                    0,
                    LastFrame));
            }
        }

        private void HandleKeyboardShortcuts()
        {
            var currentEvent = Event.current;
            if (currentEvent.type != EventType.KeyDown || EditorGUIUtility.editingTextField)
            {
                return;
            }

            if (currentEvent.keyCode == KeyCode.Space)
            {
                TogglePlayback();
                currentEvent.Use();
            }
            else if (currentEvent.keyCode == KeyCode.LeftArrow)
            {
                StopPlayback(false);
                SetFrame(currentFrame - 1);
                currentEvent.Use();
            }
            else if (currentEvent.keyCode == KeyCode.RightArrow)
            {
                StopPlayback(false);
                SetFrame(currentFrame + 1);
                currentEvent.Use();
            }
        }

        private void TogglePlayback()
        {
            if (isPlaying)
            {
                StopPlayback(false);
                return;
            }
            if (!HasValidTarget || clip == null)
            {
                SetStatus("Choose a Humanoid Animator and animation clip before playback.", MessageType.Warning);
                return;
            }

            if (currentFrame >= LastFrame)
            {
                currentFrame = 0;
            }
            playbackTime = CurrentTime;
            lastPlaybackEditorTime = EditorApplication.timeSinceStartup;
            isPlaying = true;
            EditorApplication.update -= PlaybackUpdate;
            EditorApplication.update += PlaybackUpdate;
            Repaint();
        }

        private void StopPlayback(bool resetToStart)
        {
            EditorApplication.update -= PlaybackUpdate;
            isPlaying = false;
            if (resetToStart && clip != null)
            {
                currentFrame = 0;
                playbackTime = 0f;
                SampleAtTime(0f, false);
            }
            Repaint();
        }

        private void PlaybackUpdate()
        {
            if (!isPlaying || !HasValidTarget || clip == null)
            {
                StopPlayback(false);
                return;
            }

            var now = EditorApplication.timeSinceStartup;
            var delta = Mathf.Clamp((float)(now - lastPlaybackEditorTime), 0f, 0.1f);
            lastPlaybackEditorTime = now;
            playbackTime += delta;
            if (playbackTime > clip.length)
            {
                if (loopPlayback && clip.length > 0f)
                {
                    playbackTime %= clip.length;
                }
                else
                {
                    playbackTime = clip.length;
                    currentFrame = LastFrame;
                    SampleAtTime(playbackTime, false);
                    StopPlayback(false);
                    return;
                }
            }

            currentFrame = Mathf.Clamp(Mathf.RoundToInt(playbackTime * FrameRate), 0, LastFrame);
            SampleAtTime(playbackTime, false);
            Repaint();
        }

        private void SetFrame(int frame)
        {
            currentFrame = Mathf.Clamp(frame, 0, LastFrame);
            playbackTime = CurrentTime;
            if (autoSample)
            {
                SampleCurrentFrame();
            }
            Repaint();
        }

        private void SampleCurrentFrame()
        {
            if (!HasValidTarget || clip == null)
            {
                return;
            }

            SampleAtTime(CurrentTime, true);
        }

        private void SampleAtTime(float time, bool updateStatus)
        {
            if (!HasValidTarget || clip == null)
            {
                return;
            }

            clip.SampleAnimation(targetAnimator.gameObject, Mathf.Clamp(time, 0f, clip.length));
            SceneView.RepaintAll();
            EditorApplication.QueuePlayerLoopUpdate();
            if (updateStatus)
            {
                SetStatus("Sampled frame " + currentFrame + ".", MessageType.Info);
            }
        }

        private void JumpToKey(int direction)
        {
            if (clip == null)
            {
                return;
            }

            if (cachedKeyClip != clip)
            {
                RebuildKeyCache();
            }
            var targetFrame = direction < 0
                ? summaryKeyFrames.LastOrDefault(frame => frame < currentFrame)
                : summaryKeyFrames.FirstOrDefault(frame => frame > currentFrame);
            if (direction > 0 && targetFrame <= currentFrame)
            {
                targetFrame = LastFrame;
            }
            SetFrame(targetFrame);
        }

        private void InsertSelectedBoneKey()
        {
            if (!TryCapturePose(out var muscles))
            {
                return;
            }

            var indices = GetMuscleIndices(selectedBone).ToArray();
            if (indices.Length == 0 && selectedBone != HumanBodyBones.Hips)
            {
                SetStatus("The selected bone has no Humanoid muscle curves.", MessageType.Warning);
                return;
            }

            Undo.RegisterCompleteObjectUndo(clip, "Insert Humanoid bone key");
            for (var i = 0; i < indices.Length; i++)
            {
                WriteMuscleKey(indices[i], muscles[indices[i]]);
            }
            if (selectedBone == HumanBodyBones.Hips)
            {
                WriteRootKeys();
            }
            SaveClip("Keyed " + selectedBone + " at frame " + currentFrame + ".");
        }

        private void InsertFullPoseKey()
        {
            if (!TryCapturePose(out var muscles))
            {
                return;
            }

            Undo.RegisterCompleteObjectUndo(clip, "Insert full Humanoid pose key");
            for (var muscleIndex = 0; muscleIndex < muscles.Length; muscleIndex++)
            {
                WriteMuscleKey(muscleIndex, muscles[muscleIndex]);
            }
            WriteRootKeys();
            SaveClip("Keyed the full Humanoid pose at frame " + currentFrame + ".");
        }

        private void InsertSelectedBoneLoopKeys()
        {
            if (!TryCapturePose(out var muscles))
            {
                return;
            }

            var indices = GetMuscleIndices(selectedBone).ToArray();
            if (indices.Length == 0 && selectedBone != HumanBodyBones.Hips)
            {
                SetStatus("The selected bone has no Humanoid muscle curves.", MessageType.Warning);
                return;
            }

            Undo.RegisterCompleteObjectUndo(clip, "Insert Humanoid loop pose keys");
            for (var i = 0; i < indices.Length; i++)
            {
                WriteMuscleKey(indices[i], muscles[indices[i]], 0f);
                WriteMuscleKey(indices[i], muscles[indices[i]], clip.length);
            }
            if (selectedBone == HumanBodyBones.Hips)
            {
                WriteRootKeys(0f);
                WriteRootKeys(clip.length);
            }
            SaveClip("Keyed " + selectedBone + " at the loop start and end.");
        }

        private void DeleteSelectedBoneKey()
        {
            var indices = GetMuscleIndices(selectedBone).ToArray();
            Undo.RegisterCompleteObjectUndo(clip, "Delete Humanoid bone key");
            for (var i = 0; i < indices.Length; i++)
            {
                DeleteCurveKey(HumanTrait.MuscleName[indices[i]]);
            }
            if (selectedBone == HumanBodyBones.Hips)
            {
                for (var i = 0; i < RootProperties.Length; i++)
                {
                    DeleteCurveKey(RootProperties[i]);
                }
            }
            SaveClip("Deleted " + selectedBone + " keys at frame " + currentFrame + ".");
        }

        private void DeleteFullPoseKey()
        {
            Undo.RegisterCompleteObjectUndo(clip, "Delete full Humanoid pose key");
            for (var muscleIndex = 0; muscleIndex < HumanTrait.MuscleCount; muscleIndex++)
            {
                DeleteCurveKey(HumanTrait.MuscleName[muscleIndex]);
            }
            for (var i = 0; i < RootProperties.Length; i++)
            {
                DeleteCurveKey(RootProperties[i]);
            }
            SaveClip("Deleted the full Humanoid pose key at frame " + currentFrame + ".");
        }

        private bool TryCapturePose(out float[] muscles)
        {
            muscles = null;
            if (!CanWriteClip(out var reason) || poseHandler == null)
            {
                SetStatus(reason ?? "The Humanoid pose handler is unavailable.", MessageType.Error);
                return false;
            }

            poseHandler.GetHumanPose(ref humanPose);
            muscles = humanPose.muscles;
            if (muscles == null || muscles.Length != HumanTrait.MuscleCount)
            {
                SetStatus("Unity could not read the current Humanoid pose.", MessageType.Error);
                return false;
            }
            return true;
        }

        private static IEnumerable<int> GetMuscleIndices(HumanBodyBones bone)
        {
            for (var dof = 0; dof < 3; dof++)
            {
                var index = HumanTrait.MuscleFromBone((int)bone, dof);
                if (index >= 0)
                {
                    yield return index;
                }
            }
        }

        private void WriteMuscleKey(int muscleIndex, float value)
        {
            WriteMuscleKey(muscleIndex, value, CurrentTime);
        }

        private void WriteMuscleKey(int muscleIndex, float value, float time)
        {
            WriteCurveKey(HumanTrait.MuscleName[muscleIndex], value, time);
        }

        private void WriteRootKeys()
        {
            WriteRootKeys(CurrentTime);
        }

        private void WriteRootKeys(float time)
        {
            var position = humanPose.bodyPosition;
            var rotation = humanPose.bodyRotation.normalized;
            WriteCurveKey("RootT.x", position.x, time);
            WriteCurveKey("RootT.y", position.y, time);
            WriteCurveKey("RootT.z", position.z, time);
            WriteCurveKey("RootQ.x", rotation.x, time);
            WriteCurveKey("RootQ.y", rotation.y, time);
            WriteCurveKey("RootQ.z", rotation.z, time);
            WriteCurveKey("RootQ.w", rotation.w, time);
        }

        private void WriteCurveKey(string propertyName, float value)
        {
            WriteCurveKey(propertyName, value, CurrentTime);
        }

        private void WriteCurveKey(string propertyName, float value, float time)
        {
            var binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName);
            var curve = AnimationUtility.GetEditorCurve(clip, binding) ?? new AnimationCurve();
            SetOrReplaceKey(curve, time, value);
            AnimationUtility.SetEditorCurve(clip, binding, curve);
        }

        private void DeleteCurveKey(string propertyName)
        {
            var binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName);
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null)
            {
                return;
            }

            for (var keyIndex = curve.length - 1; keyIndex >= 0; keyIndex--)
            {
                if (Mathf.Abs(curve.keys[keyIndex].time - CurrentTime) < 0.0001f)
                {
                    curve.RemoveKey(keyIndex);
                }
            }
            AnimationUtility.SetEditorCurve(clip, binding, curve.length > 0 ? curve : null);
        }

        private static void SetOrReplaceKey(AnimationCurve curve, float time, float value)
        {
            var keyIndex = -1;
            for (var i = 0; i < curve.length; i++)
            {
                if (Mathf.Abs(curve.keys[i].time - time) < 0.0001f)
                {
                    keyIndex = i;
                    break;
                }
            }

            var key = new Keyframe(time, value);
            keyIndex = keyIndex >= 0 ? curve.MoveKey(keyIndex, key) : curve.AddKey(key);
            if (keyIndex >= 0)
            {
                AnimationUtility.SetKeyLeftTangentMode(
                    curve,
                    keyIndex,
                    AnimationUtility.TangentMode.ClampedAuto);
                AnimationUtility.SetKeyRightTangentMode(
                    curve,
                    keyIndex,
                    AnimationUtility.TangentMode.ClampedAuto);
            }
        }

        private bool CanWriteClip(out string reason)
        {
            if (!HasValidTarget)
            {
                reason = "Choose a valid Humanoid Animator.";
                return false;
            }
            if (clip == null)
            {
                reason = "Choose an AnimationClip.";
                return false;
            }

            var path = AssetDatabase.GetAssetPath(clip);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            {
                reason = "Embedded FBX clips are read-only here. Create an editable .anim copy first.";
                return false;
            }
            if (!AssetDatabase.IsOpenForEdit(clip, StatusQueryOptions.UseCachedIfPossible))
            {
                reason = "The clip asset is not open for editing.";
                return false;
            }

            reason = null;
            return true;
        }

        private void SaveClip(string message)
        {
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
            RebuildKeyCache();
            SampleCurrentFrame();
            SetStatus(message, MessageType.Info);
        }

        private void DuplicateClip()
        {
            StopPlayback(false);
            var sourcePath = AssetDatabase.GetAssetPath(clip);
            if (string.IsNullOrEmpty(sourcePath))
            {
                return;
            }

            var directory = Path.GetDirectoryName(sourcePath)?.Replace('\\', '/');
            var filename = Path.GetFileNameWithoutExtension(sourcePath);
            var destination = AssetDatabase.GenerateUniqueAssetPath(
                directory + "/" + filename + "-edit.anim");
            if (!AssetDatabase.CopyAsset(sourcePath, destination))
            {
                SetStatus("Could not create the editable clip copy.", MessageType.Error);
                return;
            }

            AssetDatabase.SaveAssets();
            clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(destination);
            currentFrame = Mathf.Clamp(currentFrame, 0, LastFrame);
            RebuildKeyCache();
            Selection.activeObject = clip;
            SetStatus("Created editable copy: " + destination, MessageType.Info);
        }

        private void SetStatus(string message, MessageType type)
        {
            statusMessage = message;
            statusType = type;
            Repaint();
        }

        private static Vector3 NormalizeEuler(Vector3 euler)
        {
            return new Vector3(
                NormalizeAngle(euler.x),
                NormalizeAngle(euler.y),
                NormalizeAngle(euler.z));
        }

        private static float NormalizeAngle(float angle)
        {
            return angle > 180f ? angle - 360f : angle;
        }
    }
}
