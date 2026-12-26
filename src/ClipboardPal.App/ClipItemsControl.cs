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
    /// <param name="item">Item the list is realizing</param>
    /// <param name="index">Index of the item in the current list</param>
    /// <param name="recycleKey">Container recycle key supplied by the framework</param>
    /// <returns>A new presenter that can retain and reuse its card tree</returns>
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new CardPresenter();

    /// <summary>Lets the normal presenter assign the clip context and attach the existing template root.</summary>
    /// <param name="container">Presenter receiving the clip and its template</param>
    /// <param name="item">Current item assigned to the presenter</param>
    /// <param name="index">Index of the item in the current list</param>
    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        if (container is CardPresenter presenter && item is ClipItem && ItemTemplate is { } template)
        {
            presenter.UseTemplate(template);
        }
        base.PrepareContainerForItemOverride(container, item, index);
    }

    /// <summary>Detaches the old content before releasing its data context and any editor state.</summary>
    /// <param name="container">Presenter being cleared before reuse</param>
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
        /// <param name="template">Card template to build or reuse for the next clip</param>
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
        /// <param name="data">Content the presenter is about to display</param>
        /// <returns>Whether the content is a clip that can use the card template</returns>
        public bool Match(object? data) => data is ClipItem;

        /// <summary>Builds a fresh card only on first presentation or after releasing an edited clip.</summary>
        /// <param name="param">Clip data passed to the card template</param>
        /// <returns>The retained or newly built card tree, or null when the content is not a clip or the template supplies no control</returns>
        public Control? Build(object? param) => param is ClipItem ? _root ??= _template?.Build(param) : null;

        /// <summary>Never carry text undo history or an active composition across clip identities.</summary>
        /// <param name="e">Focus event whose source indicates whether a title editor gained focus</param>
        protected override void OnGotFocus(GotFocusEventArgs e)
        {
            _edited |= e.Source is TextBox;
            base.OnGotFocus(e);
        }

        /// <summary>Releases the previous identity even when a detached presenter is cleared.</summary>
        /// <param name="editing">Whether the previous clip had an active draft when the presenter was cleared</param>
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
