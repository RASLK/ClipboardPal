using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

/// <summary>Reuses the clip visual inside each presenter already owned by the virtualizing panel.</summary>
public sealed class ClipItemsControl : ItemsControl
{
    internal event Action<Guid>? CardRecycling;

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    /// <summary>Keeps the scope of each reusable card local to one platform-managed container.</summary>
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new CardPresenter();

    /// <summary>Lets the normal presenter assign the clip context and attach the existing template root.</summary>
    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        if (container is CardPresenter presenter && item is ClipItem && ItemTemplate is { } template)
        {
            presenter.UseTemplate(template);
        }
        base.PrepareContainerForItemOverride(container, item, index);
    }

    /// <summary>Detaches the old content before releasing its data context and any editor state.</summary>
    protected override void ClearContainerForItemOverride(Control container)
    {
        // The rename command creates a draft before focus reaches the editor. During that gap
        // there can already be undo history without a corresponding GotFocus event.
        var clip = container.DataContext as ClipItem;
        var editing = clip?.IsEditing == true;
        if (clip is not null)
        {
            CardRecycling?.Invoke(clip.Id);
        }
        base.ClearContainerForItemOverride(container);
        if (container is CardPresenter presenter)
        {
            presenter.ReleaseClip(editing);
        }
    }

    /// <summary>Retains at most one detached visual, never a second collection of history items.</summary>
    private sealed class CardPresenter : ContentPresenter, IDataTemplate
    {
        private IDataTemplate? _template;
        private Control? _root;
        private bool _edited;

        protected override Type StyleKeyOverride => typeof(ContentPresenter);

        /// <summary>Invalidates the local tree if the owner installs a new card template.</summary>
        internal void UseTemplate(IDataTemplate template)
        {
            if (!ReferenceEquals(_template, template))
            {
                _root = null;
                _template = template;
            }
            ContentTemplate = this;
        }

        /// <summary>Leaves null content untemplated so clearing the presenter also detaches the card.</summary>
        public bool Match(object? data) => data is ClipItem;

        /// <summary>Builds a fresh card only on first presentation or after releasing an edited clip.</summary>
        public Control? Build(object? param) => param is ClipItem ? _root ??= _template?.Build(param) : null;

        /// <summary>Never carry text undo history or an active composition across clip identities.</summary>
        protected override void OnGotFocus(GotFocusEventArgs e)
        {
            _edited |= e.Source is TextBox;
            base.OnGotFocus(e);
        }

        /// <summary>Releases the previous identity even when a detached presenter is cleared.</summary>
        internal void ReleaseClip(bool editing)
        {
            DataContext = null;
            if (editing || _edited)
            {
                _root = null;
                _edited = false;
            }
        }
    }
}
