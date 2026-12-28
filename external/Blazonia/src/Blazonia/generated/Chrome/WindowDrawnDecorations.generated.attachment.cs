using AC = Avalonia.Controls;
using ACC = Avalonia.Controls.Chrome;
using AvaloniaBindableObject = Avalonia.AvaloniaObject;
using Blazonia.Components;
using Blazonia.Core;
using Microsoft.AspNetCore.Components;
using System;
using System.Threading.Tasks;            
using System.Runtime.Versioning;
using Blazonia.Components.Input;

namespace Blazonia.Components
{
    [RequiresPreviewFeatures]
    internal static class WindowDrawnDecorationsInitializer
    {
        // CA2255: module initializer is the only registration hook that needs no app startup code.
        #pragma warning disable CA2255
        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void RegisterAdditionalHandlers()
        {
            AttachedPropertyRegistry.RegisterAttachedPropertyHandler("WindowDrawnDecorations.TitleBarDecorations",
                (element, value) =>
                {
                    if (value?.Equals(Avalonia.AvaloniaProperty.UnsetValue) == true)
                    {
                        element.ClearValue(ACC.WindowDrawnDecorations.TitleBarDecorationsProperty);
                    }
                    else
                    {
                        ACC.WindowDrawnDecorations.SetTitleBarDecorations((Avalonia.StyledElement)element, (ACC.TitleBarDecorations)value);
                    }
                });
        }
        #pragma warning restore CA2255
    }

    public static class WindowDrawnDecorationsExtensions
    {
        /// <summary>
        /// Defines the TitleBarDecorations attached property.
        /// </summary>
        public static StyledElement WindowDrawnDecorationsTitleBarDecorations(this StyledElement element, ACC.TitleBarDecorations value)
        {
            element.AttachedProperties["WindowDrawnDecorations.TitleBarDecorations"] = value;
        
            return element;
        }
    }

    public class WindowDrawnDecorations_Attachment : NativeControlComponentBase, INonPhysicalChild, IContainerElementHandler
    {
        /// <summary>
        /// Defines the TitleBarDecorations attached property.
        /// </summary>
        [Parameter] public ACC.TitleBarDecorations TitleBarDecorations { get; set; }

        private Avalonia.StyledElement _parent;

        public object TargetElement => _parent;

        public override Task SetParametersAsync(ParameterView parameters)
        {
            foreach (var parameterValue in parameters)
            {
                var value = parameterValue.Value;
                switch (parameterValue.Name)
                {
                    case nameof(TitleBarDecorations):
                    if (!Equals(TitleBarDecorations, value))
                    {
                        TitleBarDecorations = (ACC.TitleBarDecorations)value;
                    }
                    break;

                }
            }
        
            TryUpdateParent(_parent);
            return base.SetParametersAsync(ParameterView.Empty);
        }

        private void TryUpdateParent(object parentElement)
        {
            if (parentElement is not null)
            {
                if (TitleBarDecorations == global::Avalonia.Controls.Chrome.WindowDrawnDecorations.TitleBarDecorationsProperty.GetDefaultValue(parentElement.GetType()))
                {
                    ((Avalonia.StyledElement)parentElement).ClearValue( global::Avalonia.Controls.Chrome.WindowDrawnDecorations.TitleBarDecorationsProperty);
                }
                else
                {
                     global::Avalonia.Controls.Chrome.WindowDrawnDecorations.SetTitleBarDecorations((Avalonia.StyledElement)parentElement, TitleBarDecorations);
                }
                
            }
        }
    
        void INonPhysicalChild.SetParent(object parentElement)
        {
            var parentType = parentElement?.GetType();
            if (parentType is not null)
            {
                TitleBarDecorations = TitleBarDecorations != default ? TitleBarDecorations : global::Avalonia.Controls.Chrome.WindowDrawnDecorations.TitleBarDecorationsProperty.GetDefaultValue(parentType);

                TryUpdateParent(parentElement);
            }

            _parent = (Avalonia.StyledElement)parentElement;
        }
        
        
        public void RemoveFromParent(object parentElement)
        {
            var parentType = parentElement?.GetType();
            if (parentType is not null)
            {
                TitleBarDecorations = global::Avalonia.Controls.Chrome.WindowDrawnDecorations.TitleBarDecorationsProperty.GetDefaultValue(parentType);

                TryUpdateParent(parentElement);
            }

            _parent = null;
        }

        public void AddChild(object child, int physicalSiblingIndex)
        {
        }

        public void RemoveChild(object child, int physicalSiblingIndex)
        {
        }

        protected override void RenderAdditionalElementContent(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder, ref int sequence)
        {
            base.RenderAdditionalElementContent(builder, ref sequence);
        }
    }
}
