using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Editor.Inspector.AdapterBindings;
using Hidano.FacialControl.LipSync.Adapters;
using Hidano.FacialControl.LipSync.Adapters.Devices;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hidano.FacialControl.LipSync.Editor.Inspector
{
    [CustomPropertyDrawer(typeof(ULipSyncAdapterBinding))]
    public sealed class ULipSyncAdapterBindingDrawer : PropertyDrawer
    {
        private const string SlugPropertyName = "Slug";
        private const string AnalyzerProfilePropertyName = "_analyzerProfile";
        private const string PhonemeEntriesPropertyName = "_phonemeEntries";
        private const string MaxWeightScalePropertyName = "_maxWeightScale";
        private const string TargetLayerPropertyName = "_targetLayer";

        /// <summary>対象レイヤー未指定（先頭レイヤー）の表示。</summary>
        public const string UnspecifiedTargetLayerChoice = "(未指定: 先頭レイヤー)";
        private const string MissingTargetLayerSuffix = " (見つかりません)";

        public const string RootClassName = "facial-control-lipsync-adapter-binding";
        public const string SlugPropertyFieldName = "ulipsync-adapter-binding-slug-field";
        public const string DeviceDescriptorSectionName = "ulipsync-adapter-binding-device-section";
        public const string DeviceDescriptorHelpBoxName =
            "ulipsync-adapter-binding-device-helpbox";
        public const string AnalyzerProfileObjectFieldName = "ulipsync-adapter-binding-analyzer-profile-field";
        public const string DefaultAnalyzerProfilePlaceholderName =
            "ulipsync-adapter-binding-default-profile-placeholder";
        public const string PhonemeEntriesSectionName = "ulipsync-adapter-binding-phoneme-section";
        public const string MaxWeightScaleFieldName = "ulipsync-adapter-binding-max-weight-scale-field";
        public const string TargetLayerFieldName = "ulipsync-adapter-binding-target-layer-field";

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement();
            root.AddToClassList(RootClassName);
            root.style.marginTop = 2;
            root.style.marginBottom = 2;

            AddSlugField(root, property);
            AddTargetLayerField(root, property);
            AddDeviceDescriptorPopup(root);
            AddAnalyzerProfileField(root, property);
            AddPhonemeEntryList(root, property);
            AddMaxWeightScaleField(root, property);
            ULipSyncVoiceGateSection.Add(root, property);

            return root;
        }

        private static void AddSlugField(VisualElement root, SerializedProperty property)
        {
            SerializedProperty slugProperty = property.FindPropertyRelative(SlugPropertyName);
            if (slugProperty == null)
            {
                AddMissingFieldLabel(root, SlugPropertyName);
                return;
            }

            var field = new AdapterBindingSlugField(slugProperty, typeof(ULipSyncAdapterBinding))
            {
                name = SlugPropertyFieldName,
            };
            root.Add(field);
        }

        private static void AddTargetLayerField(VisualElement root, SerializedProperty property)
        {
            SerializedProperty layerProperty = property.FindPropertyRelative(TargetLayerPropertyName);
            if (layerProperty == null)
            {
                AddMissingFieldLabel(root, TargetLayerPropertyName);
                return;
            }

            string current = layerProperty.stringValue ?? string.Empty;
            List<string> choices = BuildTargetLayerChoices(property.serializedObject, current);
            var field = new DropdownField("対象レイヤー", choices, ToTargetLayerChoice(choices, current))
            {
                name = TargetLayerFieldName,
                tooltip = "音素ごとのソース（<slug>:a 等）を起動時に自動でつなぐレイヤー。"
                    + "レイヤーのソース欄で選ぶ必要はありません。未指定なら先頭レイヤーにつなぎます。",
            };
            field.RegisterValueChangedCallback(evt =>
            {
                SetString(property, TargetLayerPropertyName, FromTargetLayerChoice(evt.newValue));
            });
            root.Add(field);
        }

        /// <summary>Profile のレイヤー名から対象レイヤーの選択肢を作る（今の値が無ければ「見つかりません」付きで残す）。</summary>
        public static List<string> BuildTargetLayerChoices(SerializedObject serializedObject, string current)
        {
            var choices = new List<string> { UnspecifiedTargetLayerChoice };
            var profile = serializedObject != null ? serializedObject.targetObject as FacialCharacterProfileSO : null;
            if (profile != null && profile.Layers != null)
            {
                for (int i = 0; i < profile.Layers.Count; i++)
                {
                    string name = profile.Layers[i]?.name;
                    if (!string.IsNullOrEmpty(name) && !choices.Contains(name))
                    {
                        choices.Add(name);
                    }
                }
            }

            if (!string.IsNullOrEmpty(current) && !choices.Contains(current))
            {
                choices.Add(current + MissingTargetLayerSuffix);
            }

            return choices;
        }

        private static string ToTargetLayerChoice(List<string> choices, string current)
        {
            if (string.IsNullOrEmpty(current))
            {
                return UnspecifiedTargetLayerChoice;
            }

            return choices.Contains(current) ? current : current + MissingTargetLayerSuffix;
        }

        private static string FromTargetLayerChoice(string choice)
        {
            if (string.IsNullOrEmpty(choice) || choice == UnspecifiedTargetLayerChoice)
            {
                return string.Empty;
            }

            return choice.EndsWith(MissingTargetLayerSuffix, System.StringComparison.Ordinal)
                ? choice.Substring(0, choice.Length - MissingTargetLayerSuffix.Length)
                : choice;
        }

        private static void AddDeviceDescriptorPopup(VisualElement root)
        {
            var section = new VisualElement
            {
                name = DeviceDescriptorSectionName,
            };
            section.style.marginTop = 4;

            var helpBox = new HelpBox(
                "マイクデバイス未選択時は OnStart で警告が出力されます。"
                + "デバイス選択はマシンごとに PlayerPrefs に保存され、キャラ Profile には残りません。",
                HelpBoxMessageType.Info)
            {
                name = DeviceDescriptorHelpBoxName,
            };

            DeviceDescriptor initialDescriptor = LipSyncDeviceStore.Load();
            var popup = new DeviceDescriptorPopup(
                initialDescriptor,
                descriptor =>
                {
                    LipSyncDeviceStore.Save(descriptor);
                    ApplyDeviceDescriptorHelpBoxVisibility(helpBox, descriptor);
                });

            ApplyDeviceDescriptorHelpBoxVisibility(helpBox, initialDescriptor);

            section.Add(popup);
            section.Add(helpBox);
            root.Add(section);
        }

        private static void ApplyDeviceDescriptorHelpBoxVisibility(
            HelpBox helpBox,
            DeviceDescriptor descriptor)
        {
            helpBox.style.display = string.IsNullOrEmpty(descriptor.DeviceName)
                ? DisplayStyle.Flex
                : DisplayStyle.None;
        }

        private static void AddAnalyzerProfileField(VisualElement root, SerializedProperty property)
        {
            SerializedProperty profileProperty =
                property.FindPropertyRelative(AnalyzerProfilePropertyName);
            if (profileProperty == null)
            {
                AddMissingFieldLabel(root, AnalyzerProfilePropertyName);
                return;
            }

            var field = new ObjectField("Analyzer Profile")
            {
                name = AnalyzerProfileObjectFieldName,
                objectType = typeof(uLipSync.Profile),
                allowSceneObjects = false,
            };
            field.SetValueWithoutNotify(profileProperty.objectReferenceValue);

            var placeholder = new HelpBox(
                "未指定時はパッケージ同梱既定 Profile を使用します。",
                HelpBoxMessageType.Info)
            {
                name = DefaultAnalyzerProfilePlaceholderName,
            };
            ApplyDefaultProfilePlaceholderVisibility(
                placeholder,
                profileProperty.objectReferenceValue);

            field.RegisterValueChangedCallback(evt =>
            {
                SetObjectReference(property, AnalyzerProfilePropertyName, evt.newValue);
                ApplyDefaultProfilePlaceholderVisibility(placeholder, evt.newValue);
            });

            root.Add(field);
            root.Add(placeholder);
        }

        private static void AddPhonemeEntryList(VisualElement root, SerializedProperty property)
        {
            SerializedProperty entriesProperty =
                property.FindPropertyRelative(PhonemeEntriesPropertyName);
            if (entriesProperty == null)
            {
                AddMissingFieldLabel(root, PhonemeEntriesPropertyName);
                return;
            }

            var section = new VisualElement
            {
                name = PhonemeEntriesSectionName,
            };
            section.style.marginTop = 4;
            section.Add(new PhonemeEntryListView(entriesProperty));
            root.Add(section);
        }

        private static void AddMaxWeightScaleField(VisualElement root, SerializedProperty property)
        {
            SerializedProperty scaleProperty =
                property.FindPropertyRelative(MaxWeightScalePropertyName);
            if (scaleProperty == null)
            {
                AddMissingFieldLabel(root, MaxWeightScalePropertyName);
                return;
            }

            var field = new FloatField("Max Weight Scale")
            {
                name = MaxWeightScaleFieldName,
            };
            field.SetValueWithoutNotify(scaleProperty.floatValue);
            field.RegisterValueChangedCallback(evt =>
            {
                SetFloat(property, MaxWeightScalePropertyName, Mathf.Max(0f, evt.newValue));
            });
            root.Add(field);
        }

        private static void SetObjectReference(
            SerializedProperty rootProperty,
            string relativePath,
            Object value)
        {
            SerializedObject serializedObject = rootProperty.serializedObject;
            serializedObject.Update();

            SerializedProperty property = FindFreshRelativeProperty(rootProperty, relativePath);
            if (property != null)
            {
                property.objectReferenceValue = value;
                serializedObject.ApplyModifiedProperties();
                MarkTargetDirty(serializedObject);
            }
        }

        private static void SetFloat(
            SerializedProperty rootProperty,
            string relativePath,
            float value)
        {
            SerializedObject serializedObject = rootProperty.serializedObject;
            serializedObject.Update();

            SerializedProperty property = FindFreshRelativeProperty(rootProperty, relativePath);
            if (property != null)
            {
                property.floatValue = value;
                serializedObject.ApplyModifiedProperties();
                MarkTargetDirty(serializedObject);
            }
        }

        private static void SetString(
            SerializedProperty rootProperty,
            string relativePath,
            string value)
        {
            SerializedObject serializedObject = rootProperty.serializedObject;
            serializedObject.Update();

            SerializedProperty property = FindFreshRelativeProperty(rootProperty, relativePath);
            if (property != null)
            {
                property.stringValue = value ?? string.Empty;
                serializedObject.ApplyModifiedProperties();
                MarkTargetDirty(serializedObject);
            }
        }

        private static SerializedProperty FindFreshRelativeProperty(
            SerializedProperty rootProperty,
            string relativePath)
        {
            SerializedProperty freshRoot =
                rootProperty.serializedObject.FindProperty(rootProperty.propertyPath);
            return (freshRoot ?? rootProperty).FindPropertyRelative(relativePath);
        }

        private static void ApplyDefaultProfilePlaceholderVisibility(
            HelpBox placeholder,
            Object profile)
        {
            placeholder.style.display = profile == null ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static void MarkTargetDirty(SerializedObject serializedObject)
        {
            if (serializedObject.targetObject != null)
            {
                EditorUtility.SetDirty(serializedObject.targetObject);
            }
        }

        private static void AddMissingFieldLabel(VisualElement root, string relativePath)
        {
            root.Add(new Label($"<missing field: {relativePath}>"));
        }
    }
}
