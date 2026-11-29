using System;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace RimeRime.CapFitter.Editor
{
    internal static class CapFitterConfiguration
    {
        internal static void EnsureNames(RimeRimeCapFitter builder)
        {
            if (builder == null) return;
            if (builder.menuMode == CapFitterMenuMode.Legacy)
            {
                var mode = builder.EffectiveMenuMode;
                if (mode == CapFitterMenuMode.Custom) builder.toggleDefaultOn = true;
                builder.menuMode = mode;
            }
            var siblings = RimeRimeCapFitterPriority.GetBuildersInPriorityOrder(
                builder.transform.root.GetComponentsInChildren<RimeRimeCapFitter>(true)).ToList();
            bool duplicate = !string.IsNullOrEmpty(builder.generatedIdentity) && siblings
                .TakeWhile(b => b != builder).Any(b => b.generatedIdentity == builder.generatedIdentity);
            if (string.IsNullOrEmpty(builder.generatedIdentity) || duplicate)
            {
                builder.generatedIdentity = Guid.NewGuid().ToString("N");
                if (duplicate)
                {
                    // A copied component must never update the original hat's generated menu.
                    if (siblings.Any(b => b != builder && b.generatedToggleObject != null &&
                                          b.generatedToggleObject == builder.generatedToggleObject))
                        builder.generatedToggleObject = null;
                    builder.parameterName = "CapFitter_" + builder.generatedIdentity;
                    builder.blendShapeName = builder.parameterName + "_Fit";
                }
            }
            if (string.IsNullOrWhiteSpace(builder.menuLabel) || builder.menuLabel == "Hat")
                builder.menuLabel = builder.gameObject.name;

            // Preserve existing shape names: external animation clips bind to these strings.
            if (builder.namingVersion == 0)
            {
                if (string.IsNullOrWhiteSpace(builder.parameterName) || builder.parameterName == "Hat_Fit")
                    builder.parameterName = "CapFitter_" + builder.generatedIdentity;
                builder.namingVersion = 1;
            }
            if (string.IsNullOrWhiteSpace(builder.blendShapeName))
                builder.blendShapeName = "CapFitter_" + builder.generatedIdentity + "_Fit";
            if (string.IsNullOrWhiteSpace(builder.parameterName))
                builder.parameterName = "CapFitter_" + builder.generatedIdentity;
        }

        internal static void SyncGeneratedToggleSettings(RimeRimeCapFitter builder, bool useUndo)
        {
            if (builder.EffectiveMenuMode != CapFitterMenuMode.ModularAvatar) return;
            GameObject toggle = builder.generatedToggleObject;
            if (toggle == null) return;
            ModularAvatarMenuItem item = toggle.GetComponent<ModularAvatarMenuItem>();
            ModularAvatarParameters parameters = toggle.GetComponent<ModularAvatarParameters>();
            string oldParameter = item != null && item.Control != null && item.Control.parameter != null
                ? item.Control.parameter.name : builder.parameterName;
            if (item != null && item.Control != null)
            {
                if (useUndo) Undo.RecordObject(item, "Update CapFitter menu settings");
                item.Control.name = builder.menuLabel;
                item.label = builder.menuLabel;
                item.isDefault = builder.toggleDefaultOn;
                if (item.Control.parameter != null) item.Control.parameter.name = builder.parameterName;
                EditorUtility.SetDirty(item);
            }
            if (parameters != null && parameters.parameters != null)
            {
                if (useUndo) Undo.RecordObject(parameters, "Update CapFitter parameter settings");
                for (int i = 0; i < parameters.parameters.Count; i++)
                {
                    ParameterConfig parameter = parameters.parameters[i];
                    if (parameter.nameOrPrefix != oldParameter && parameter.nameOrPrefix != builder.parameterName) continue;
                    parameter.nameOrPrefix = builder.parameterName;
                    parameter.defaultValue = builder.toggleDefaultOn ? 1f : 0f;
                    parameter.hasExplicitDefaultValue = true;
                    parameters.parameters[i] = parameter;
                }
                EditorUtility.SetDirty(parameters);
            }
        }

    }
}
