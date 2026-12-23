using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using Mode = Mine.SSVGI.SSVGIManager.DisplayMode;

namespace Mine.SSVGI.Editor
{
    /// <summary>Keep the everyday views separate from the full set of validation modes.</summary>
    [CustomEditor(typeof(SSVGIManager)), CanEditMultipleObjects]
    public sealed class SSVGIManagerInspector : UnityEditor.Editor
    {
        static readonly Mode[] Views =
        {
            Mode.VertexGI, Mode.BaseOnly, Mode.VertexDistribution, Mode.ScreenInput, Mode.FragOutput
        };

        static string Label(Mode mode) => ObjectNames.NicifyVariableName(mode.ToString());

        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            var display = serializedObject.FindProperty(nameof(SSVGIManager.display));
            var input = serializedObject.FindProperty(nameof(SSVGIManager.input));
            var menu = new DropdownField("Display", new List<string>(Array.ConvertAll(Views, Label)), 0);
            menu.AddToClassList(BaseField<string>.alignedFieldUssClassName);
            var radius = new PropertyField(serializedObject.FindProperty(nameof(SSVGIManager.vertexRadius)));
            var source = new PropertyField(input);

            void RefreshView(SerializedProperty property)
            {
                var mode = (Mode)property.intValue;
                menu.showMixedValue = property.hasMultipleDifferentValues;
                // A diagnostic already active in a scene stays intact until the user changes it.
                menu.SetValueWithoutNotify(Label(mode));
                radius.style.display = mode == Mode.VertexDistribution && !menu.showMixedValue
                    ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void RefreshInput(SerializedProperty property)
            {
                source.style.display = property.hasMultipleDifferentValues ||
                    property.intValue != (int)SSVGIManager.InputMode.DiffuseGI ? DisplayStyle.Flex : DisplayStyle.None;
            }

            menu.RegisterValueChangedCallback(evt =>
            {
                int index = menu.choices.IndexOf(evt.newValue);
                if (index < 0) return;
                serializedObject.Update();
                display.intValue = (int)Views[index];
                serializedObject.ApplyModifiedProperties();
                RefreshView(display);
            });
            RefreshView(display);
            RefreshInput(input);
            root.TrackPropertyValue(display, RefreshView);
            root.TrackPropertyValue(input, RefreshInput);

            var field = serializedObject.GetIterator();
            for (bool first = true; field.NextVisible(first); first = false)
            {
                switch (field.name)
                {
                    case nameof(SSVGIManager.display): root.Add(menu); break;
                    case nameof(SSVGIManager.vertexRadius): root.Add(radius); break;
                    case nameof(SSVGIManager.input): root.Add(source); break;
                    default:
                        var control = new PropertyField(field.Copy());
                        control.SetEnabled(field.name != "m_Script");
                        root.Add(control);
                        break;
                }
            }
            return root;
        }
    }
}
