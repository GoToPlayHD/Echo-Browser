using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser
{
    /// <summary>Lesezeichenleiste, Lesezeichen-Gruppen und deren Drag & Drop.</summary>
    public partial class MainWindow
    {
        #region Bookmarks Bar Reordering & Interactions

        private void CheckBookmarkStatus()
        {
            bool isPage = ActiveTab != null && !IsStartPage(ActiveTab.Url);
            bool isBookmarked = isPage && _bookmarkService.IsBookmarked(ActiveTab!.Url);
            pathBookmarkStar.SetResourceReference(System.Windows.Shapes.Path.DataProperty, isBookmarked ? "IconStarFilled" : "IconStar");
            pathBookmarkStar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, isBookmarked ? "StatusWarningBrush" : "AccentSilverDimBrush");
            btnBookmark.ToolTip = Tr.Get(!isPage ? "Bookmark_StartPageTooltip" : isBookmarked ? "Bookmark_EditTooltip" : "Bookmark_SaveTooltip");
        }

        /// <summary>
        /// Stern oder Strg+D: neue Seite sofort speichern, bei einer gespeicherten das Bearbeiten öffnen – ein zweiter
        /// Klick löscht also nichts mehr.
        /// </summary>
        private void BtnBookmark_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveTab == null || string.IsNullOrWhiteSpace(ActiveTab.Url) || IsStartPage(ActiveTab.Url)) return;

            if (_bookmarkService.Find(ActiveTab.Url).Bookmark is { } existing)
            {
                if (!ClosedByThisClick(popupAddBookmark)) OpenEditBookmark(existing, btnBookmark);
                return;
            }

            string title = string.IsNullOrWhiteSpace(ActiveTab.Title) ? ActiveTab.Url : ActiveTab.Title;
            var added = _bookmarkService.AddBookmark(title, ActiveTab.Url);
            ShowToast(Tr.Get("Bookmark_SavedToast"), Tr.Get("Bookmark_EditAction"), () => OpenEditBookmark(added, btnBookmark));
        }

        /// <summary>Lesezeichen öffnen; mit gedrückter Strg-Taste in einem neuen Tab im Hintergrund (wie ein Link).</summary>
        private void OpenBookmark(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                AddNewTab(url, activateTab: false);
                return;
            }
            NavigateToInput(url);
            ActiveTab?.WebView?.Focus();
        }

        private void BookmarkChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string url }) OpenBookmark(url);
        }

        private void MenuItemOpenBookmarkNewTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: Bookmark bookmark }) AddNewTab(bookmark.Url);
        }

        private void MenuItemEditBookmark_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: Bookmark bookmark } item) OpenEditBookmark(bookmark, OwnerOf(item));
        }

        private void MenuItemDeleteBookmark_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: Bookmark bookmark } item) return;
            var list = FindVisualParent<ItemsControl>(OwnerOf(item));
            // Erst wenn das Menü zu ist: Es gibt den Fokus vorher noch an den gelöschten Eintrag zurück
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => DeleteBookmark(bookmark, list));
        }

        /// <summary>Entf löscht den Eintrag mit dem Fokus – in Leiste, Seitenleiste und Gruppe.</summary>
        private void BookmarkList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.OriginalSource is not FrameworkElement { DataContext: Bookmark bookmark }) return;
            DeleteBookmark(bookmark, (ItemsControl)sender);
            e.Handled = true;
        }

        private void MenuItemMoveBookmarkBack_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: Bookmark bookmark }) _bookmarkService.Move(bookmark, -1);
        }

        private void MenuItemMoveBookmarkForward_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: Bookmark bookmark }) _bookmarkService.Move(bookmark, +1);
        }

        /// <summary>Element, dessen Kontextmenü den Eintrag enthält.</summary>
        private static FrameworkElement? OwnerOf(MenuItem item) =>
            (item.Parent as ContextMenu)?.PlacementTarget as FrameworkElement;

        /// <summary>
        /// Lesezeichen oder ganze Gruppe löschen – ohne Rückfrage, dafür mit »Rückgängig«. Stand der Fokus in der Liste,
        /// geht er an den Nachbarn, sonst finge die Tastatur wieder oben im Fenster an.
        /// </summary>
        private void DeleteBookmark(Bookmark bookmark, ItemsControl? list = null)
        {
            int index = list is { IsKeyboardFocusWithin: true } ? list.Items.IndexOf(bookmark) : -1;
            if (_bookmarkService.RemoveBookmark(bookmark) is not { } removed) return;
            if (index >= 0) FocusBookmarkAt(list!, index);
            ShowToast(
                bookmark.IsGroup
                    ? Tr.Format("Bookmark_GroupDeletedToast", bookmark.Title, bookmark.Children.Count)
                    : Tr.Format("Bookmark_DeletedToast", bookmark.Title),
                Tr.Get("Common_Undo"), () => _bookmarkService.Restore(removed));
        }

        private static void FocusBookmarkAt(ItemsControl list, int index)
        {
            if (list.Items.Count == 0) return;
            list.UpdateLayout();
            var container = list.ItemContainerGenerator.ContainerFromIndex(Math.Min(index, list.Items.Count - 1)) as FrameworkElement;
            container?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        // Bookmark Drag-and-Drop Reordering with Live Feedback
        /// <summary>Gesperrte Leiste: Lesezeichen und Gruppen bleiben, wo sie sind (Rechtsklick auf die Leiste).</summary>
        private static bool IsBookmarksBarLocked => AppSettingsService.Instance.Settings.IsBookmarksBarLocked;

        // Häkchen aktuell halten – die Sperre gilt für alle Fenster
        private void BookmarksBar_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
            menuLockBookmarksBar.IsChecked = IsBookmarksBarLocked;

        private void MenuLockBookmarksBar_Changed(object sender, RoutedEventArgs e)
        {
            if (menuLockBookmarksBar.IsChecked == IsBookmarksBarLocked) return;
            AppSettingsService.Instance.Settings.IsBookmarksBarLocked = menuLockBookmarksBar.IsChecked;
            AppSettingsService.Instance.Save();
        }

        private void BookmarkChip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsBookmarksBarLocked) return;
            if (sender is FrameworkElement fe && fe.DataContext is Bookmark bm)
            {
                _bmDragStartPoint = e.GetPosition(null);
                _draggedBookmark = bm;
            }
        }

        private void BookmarkChip_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && _draggedBookmark != null)
            {
                Point currentPos = e.GetPosition(null);
                Vector diff = _bmDragStartPoint - currentPos;

                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    if (sender is FrameworkElement fe)
                    {
                        var data = new DataObject("EchoBookmark", _draggedBookmark);
                        DragDrop.DoDragDrop(fe, data, DragDropEffects.Move);
                        ForgetPressOnOpener();
                        _draggedBookmark = null;
                        // Live-Umsortierung sichern – auch wenn außerhalb der Leiste losgelassen wurde
                        _bookmarkService.SaveBookmarks();
                    }
                }
            }
        }

        private void BookmarkChip_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _draggedBookmark = null;
        }

        private void BookmarkChip_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark"))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;

                // Live reorder between top-level items (bookmarks and groups) – dropping onto a group chip nests instead
                if (e.Data.GetData("EchoBookmark") is Bookmark sourceBm &&
                    sender is FrameworkElement fe && fe.DataContext is Bookmark targetBm)
                {
                    if (sourceBm != targetBm && !targetBm.IsGroup &&
                        Bookmarks.Contains(sourceBm) && Bookmarks.Contains(targetBm))
                    {
                        int oldIndex = Bookmarks.IndexOf(sourceBm);
                        int newIndex = Bookmarks.IndexOf(targetBm);
                        if (oldIndex >= 0 && newIndex >= 0)
                        {
                            // Gespeichert wird beim Loslassen (Drop) – nicht bei jedem Zwischenschritt
                            Bookmarks.Move(oldIndex, newIndex);
                        }
                    }
                }
            }
        }

        private void BookmarkChip_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark") &&
                e.Data.GetData("EchoBookmark") is Bookmark sourceBm &&
                sender is FrameworkElement fe && fe.DataContext is Bookmark targetBm)
            {
                e.Handled = true;
                popupBookmarkGroup.IsOpen = false;

                if (sourceBm != targetBm)
                {
                    // If sourceBm was in a group, remove from group and insert next to targetBm in top-level Bookmarks
                    Bookmark? parentGroup = null;
                    if (e.Data.GetDataPresent("EchoBookmarkSourceGroup") &&
                        e.Data.GetData("EchoBookmarkSourceGroup") is Bookmark sg)
                    {
                        parentGroup = sg;
                    }
                    else
                    {
                        parentGroup = Bookmarks.FirstOrDefault(b => b.IsGroup && b.Children.Contains(sourceBm));
                    }

                    if (parentGroup != null)
                    {
                        parentGroup.Children.Remove(sourceBm);

                        int targetIndex = Bookmarks.IndexOf(targetBm);
                        if (targetIndex >= 0)
                        {
                            Bookmarks.Insert(targetIndex, sourceBm);
                        }
                        else
                        {
                            Bookmarks.Add(sourceBm);
                        }

                        _bookmarkService.SaveBookmarks();
                    }
                    else if (Bookmarks.Contains(sourceBm) && Bookmarks.Contains(targetBm))
                    {
                        int oldIndex = Bookmarks.IndexOf(sourceBm);
                        int targetIndex = Bookmarks.IndexOf(targetBm);
                        if (oldIndex >= 0 && targetIndex >= 0 && oldIndex != targetIndex)
                        {
                            Bookmarks.Move(oldIndex, targetIndex);
                        }
                        // Auch die Live-Umsortierung aus DragOver sichern
                        _bookmarkService.SaveBookmarks();
                    }
                }
            }
            else
            {
                e.Handled = true;
            }
        }

        private void BookmarksBar_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark"))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        }

        private void BookmarksBar_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark") &&
                e.Data.GetData("EchoBookmark") is Bookmark sourceBm)
            {
                e.Handled = true;
                popupBookmarkGroup.IsOpen = false;

                // Check if bookmark was in a group
                Bookmark? parentGroup = null;
                if (e.Data.GetDataPresent("EchoBookmarkSourceGroup") &&
                    e.Data.GetData("EchoBookmarkSourceGroup") is Bookmark sg)
                {
                    parentGroup = sg;
                }
                else
                {
                    parentGroup = Bookmarks.FirstOrDefault(b => b.IsGroup && b.Children.Contains(sourceBm));
                }

                if (parentGroup != null)
                {
                    parentGroup.Children.Remove(sourceBm);
                }
                else if (Bookmarks.Contains(sourceBm))
                {
                    Bookmarks.Remove(sourceBm);
                }

                // Determine insertion index based on mouse position relative to itemsBookmarksBar
                Point dropPos = e.GetPosition(itemsBookmarksBar);
                int dropIndex = GetBookmarkDropIndexAtPoint(dropPos);
                if (dropIndex >= 0 && dropIndex <= Bookmarks.Count)
                {
                    Bookmarks.Insert(dropIndex, sourceBm);
                }
                else
                {
                    Bookmarks.Add(sourceBm);
                }

                _bookmarkService.SaveBookmarks();
            }
        }

        private int GetBookmarkDropIndexAtPoint(Point pointInItemsControl)
        {
            if (itemsBookmarksBar == null || Bookmarks.Count == 0) return Bookmarks.Count;

            for (int i = 0; i < itemsBookmarksBar.Items.Count; i++)
            {
                var container = itemsBookmarksBar.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                if (container != null && container.IsLoaded)
                {
                    try
                    {
                        GeneralTransform transform = container.TransformToAncestor(itemsBookmarksBar);
                        Point containerPos = transform.Transform(new Point(0, 0));
                        double containerMidX = containerPos.X + (container.ActualWidth / 2.0);

                        if (pointInItemsControl.X < containerMidX)
                        {
                            return i;
                        }
                    }
                    catch
                    {
                        // Fallback if transform fails
                    }
                }
            }

            return Bookmarks.Count;
        }

        private void GroupChip_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark"))
            {
                if (e.Data.GetData("EchoBookmark") is Bookmark draggedGroup && draggedGroup.IsGroup)
                {
                    // Eine Gruppe auf eine andere: nur umsortieren (Gruppen lassen sich nicht verschachteln)
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                    if (sender is FrameworkElement target && target.DataContext is Bookmark targetGroup && targetGroup != draggedGroup)
                    {
                        int oldIndex = Bookmarks.IndexOf(draggedGroup);
                        int newIndex = Bookmarks.IndexOf(targetGroup);
                        if (oldIndex >= 0 && newIndex >= 0) Bookmarks.Move(oldIndex, newIndex);
                    }
                }
                else if (e.Data.GetData("EchoBookmark") is Bookmark sourceBm && !sourceBm.IsGroup)
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;

                    if (sender is FrameworkElement fe)
                    {
                        var border = FindVisualChild<Border>(fe, b => b.Name == "groupChipBorder") ?? FindVisualChild<Border>(fe);
                        if (border != null)
                        {
                            border.SetResourceReference(Border.BorderBrushProperty, "AccentSilverBrightBrush");
                            border.SetResourceReference(Border.BackgroundProperty, "BookmarkItemHoverBrush");
                        }
                    }
                }
            }
        }

        private void GroupChip_DragLeave(object sender, DragEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                var border = FindVisualChild<Border>(fe, b => b.Name == "groupChipBorder") ?? FindVisualChild<Border>(fe);
                if (border != null)
                {
                    border.ClearValue(Border.BorderBrushProperty);
                    border.ClearValue(Border.BackgroundProperty);
                }
            }
        }

        private void GroupChip_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData("EchoBookmark") is Bookmark { IsGroup: true })
            {
                // Gruppe umsortiert (siehe GroupChip_DragOver)
                e.Handled = true;
                _bookmarkService.SaveBookmarks();
                return;
            }

            if (sender is FrameworkElement fe && fe.DataContext is Bookmark targetGroup && targetGroup.IsGroup)
            {
                var border = FindVisualChild<Border>(fe, b => b.Name == "groupChipBorder") ?? FindVisualChild<Border>(fe);
                if (border != null)
                {
                    border.ClearValue(Border.BorderBrushProperty);
                    border.ClearValue(Border.BackgroundProperty);
                }

                if (e.Data.GetDataPresent("EchoBookmark") &&
                    e.Data.GetData("EchoBookmark") is Bookmark sourceBm &&
                    !sourceBm.IsGroup &&
                    sourceBm != targetGroup)
                {
                    popupBookmarkGroup.IsOpen = false;

                    // Remove from top-level Bookmarks or from another group
                    if (Bookmarks.Contains(sourceBm))
                    {
                        Bookmarks.Remove(sourceBm);
                    }
                    else
                    {
                        foreach (var g in Bookmarks.Where(b => b.IsGroup))
                        {
                            if (g.Children.Contains(sourceBm))
                            {
                                g.Children.Remove(sourceBm);
                                break;
                            }
                        }
                    }

                    // Add to target group
                    targetGroup.Children.Add(sourceBm);
                    _bookmarkService.SaveBookmarks();
                    e.Handled = true;
                }
            }
        }

        #region Bookmarks Bar Empty Space & Group Handling

        private void InitializeBookmarkFormPanels()
        {
            addBookmarkPanel.BookmarkCreated += (title, url, targetGroup) =>
            {
                _bookmarkService.AddBookmark(title, url, targetGroup);
                popupAddBookmark.IsOpen = false;
            };
            addBookmarkPanel.EditSaved += () => popupAddBookmark.IsOpen = false;
            addBookmarkPanel.Cancelled += () => popupAddBookmark.IsOpen = false;
            addBookmarkPanel.RemoveRequested += bookmark =>
            {
                popupAddBookmark.IsOpen = false;
                DeleteBookmark(bookmark);
            };
            // Ein offenes Gruppen-Flyout folgt jeder Änderung – auch »Rückgängig« oder einem anderen Fenster
            _bookmarkService.Changed += RefreshGroupFlyout;
            Closed += (s, e) => _bookmarkService.Changed -= RefreshGroupFlyout;

            addGroupPanel.GroupCreated += name =>
            {
                _bookmarkService.AddGroup(name);
                popupAddGroup.IsOpen = false;
            };
            addGroupPanel.Cancelled += () => popupAddGroup.IsOpen = false;
        }

        private void MenuAddBookmark_Click(object sender, RoutedEventArgs e)
        {
            OpenAddBookmarkDialog(null);
        }

        private void MenuAddGroup_Click(object sender, RoutedEventArgs e)
        {
            popupAddGroup.PlacementTarget = BookmarkFormAnchor(null);
            addGroupPanel.Prepare();
            popupAddGroup.IsOpen = true;
            FocusWpfInput(addGroupPanel.InitialFocusTarget);
        }

        private void OpenAddBookmarkDialog(Bookmark? preselectedGroup)
        {
            bool hasPage = ActiveTab != null && !IsStartPage(ActiveTab.Url);
            addBookmarkPanel.Prepare(
                hasPage ? ActiveTab!.Title : "",
                hasPage ? ActiveTab!.Url : "",
                Bookmarks.Where(b => b.IsGroup),
                preselectedGroup);
            OpenBookmarkForm(null);
        }

        private void OpenEditBookmark(Bookmark bookmark, FrameworkElement? anchor)
        {
            addBookmarkPanel.PrepareEdit(bookmark);
            OpenBookmarkForm(anchor);
        }

        private void OpenBookmarkForm(FrameworkElement? anchor)
        {
            popupAddBookmark.PlacementTarget = BookmarkFormAnchor(anchor);
            popupAddBookmark.IsOpen = true;
            FocusWpfInput(addBookmarkPanel.InitialFocusTarget);
        }

        /// <summary>Formulare hängen am angeklickten Element; ist es (oder die Lesezeichenleiste) nicht zu sehen, am Stern.</summary>
        private FrameworkElement BookmarkFormAnchor(FrameworkElement? anchor) =>
            anchor is { IsVisible: true } ? anchor : borderBookmarksBar.IsVisible ? borderBookmarksBar : btnBookmark;

        private void GroupChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && ((fe.Tag as Bookmark) ?? (fe.DataContext as Bookmark)) is Bookmark group && group.IsGroup)
            {
                ShowGroupPopup(group, fe, PlacementMode.Bottom);
            }
        }

        /// <summary>Gruppen-Flyout – unter einem Gruppen-Chip der Lesezeichenleiste oder rechts neben der Seitenleiste.</summary>
        private void ShowGroupPopup(Bookmark group, FrameworkElement anchor, PlacementMode placement)
        {
            if (ClosedByThisClick(popupBookmarkGroup)) return;

            _activeGroupForPopup = group;
            itemsGroupBookmarks.ItemsSource = group.Children;
            RefreshGroupFlyout();

            popupBookmarkGroup.Placement = placement;
            popupBookmarkGroup.PlacementTarget = anchor;
            popupBookmarkGroup.IsOpen = true;
        }

        private void RefreshGroupFlyout()
        {
            if (_activeGroupForPopup is not { } group) return;
            txtBookmarkGroupName.Text = group.Title;
            txtBookmarkGroupCount.Text = group.Children.Count.ToString();
            txtGroupEmptyState.Visibility = group.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnCloseGroupPopup_Click(object sender, RoutedEventArgs e)
        {
            popupBookmarkGroup.IsOpen = false;
        }

        private void BtnAddBookmarkToCurrentGroup_Click(object sender, RoutedEventArgs e)
        {
            var group = _activeGroupForPopup;
            popupBookmarkGroup.IsOpen = false;
            OpenAddBookmarkDialog(group);
        }

        private void BtnDeleteCurrentGroup_Click(object sender, RoutedEventArgs e)
        {
            popupBookmarkGroup.IsOpen = false;
            if (_activeGroupForPopup != null) DeleteBookmark(_activeGroupForPopup);
        }

        private void GroupBookmarkItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is Bookmark bm)
            {
                _bmDragStartPoint = e.GetPosition(null);
                _draggedBookmark = bm;
            }
        }

        private void GroupBookmarkItem_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (IsBookmarksBarLocked) return;
            if (e.LeftButton == MouseButtonState.Pressed && _draggedBookmark != null)
            {
                Point currentPos = e.GetPosition(null);
                Vector diff = _bmDragStartPoint - currentPos;

                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    var bm = _draggedBookmark;
                    var sourceGroup = _activeGroupForPopup;

                    var data = new DataObject("EchoBookmark", bm);
                    if (sourceGroup != null)
                    {
                        data.SetData("EchoBookmarkSourceGroup", sourceGroup);
                    }

                    try
                    {
                        popupBookmarkGroup.StaysOpen = true;
                        DragDrop.DoDragDrop(this, data, DragDropEffects.Move);
                        ForgetPressOnOpener();
                    }
                    finally
                    {
                        popupBookmarkGroup.StaysOpen = false;
                        _draggedBookmark = null;
                    }
                }
            }
        }

        private void GroupBookmarkItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _draggedBookmark = null;

        private void GroupBookmarkItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: Bookmark bookmark }) return;
            // Mit Strg bleibt das Flyout offen, um mehrere nacheinander zu öffnen
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) popupBookmarkGroup.IsOpen = false;
            OpenBookmark(bookmark.Url);
        }

        /// <summary>Mittelklick auf ein Lesezeichen (Leiste oder Seitenleiste): in neuem Tab öffnen – wie im Gruppen-Flyout.</summary>
        private void Bookmark_MiddleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { DataContext: Bookmark { IsGroup: false } bm } &&
                !string.IsNullOrWhiteSpace(bm.Url))
            {
                e.Handled = true;
                AddNewTab(bm.Url);
            }
        }

        private void GroupBookmarkItem_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement fe && fe.DataContext is Bookmark bm)
            {
                popupBookmarkGroup.IsOpen = false;
                AddNewTab(bm.Url);
            }
        }

        private void MenuGroupBookmarkOpenNewTab_Click(object sender, RoutedEventArgs e)
        {
            popupBookmarkGroup.IsOpen = false;
            MenuItemOpenBookmarkNewTab_Click(sender, e);
        }

        private void MenuGroupBookmarkEdit_Click(object sender, RoutedEventArgs e)
        {
            var anchor = popupBookmarkGroup.PlacementTarget as FrameworkElement;
            popupBookmarkGroup.IsOpen = false;
            if (sender is MenuItem { Tag: Bookmark bookmark }) OpenEditBookmark(bookmark, anchor);
        }

        private void MenuGroupBookmarkMoveToBar_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: Bookmark bookmark } && _activeGroupForPopup?.Children.Remove(bookmark) == true)
            {
                Bookmarks.Add(bookmark);
                _bookmarkService.SaveBookmarks();
            }
        }

        private void GroupBookmarkItem_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark"))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;

                if (e.Data.GetData("EchoBookmark") is Bookmark sourceBm &&
                    sender is FrameworkElement fe && fe.DataContext is Bookmark targetBm &&
                    _activeGroupForPopup != null)
                {
                    if (sourceBm != targetBm && _activeGroupForPopup.Children.Contains(sourceBm) && _activeGroupForPopup.Children.Contains(targetBm))
                    {
                        int oldIndex = _activeGroupForPopup.Children.IndexOf(sourceBm);
                        int newIndex = _activeGroupForPopup.Children.IndexOf(targetBm);
                        if (oldIndex >= 0 && newIndex >= 0)
                        {
                            _activeGroupForPopup.Children.Move(oldIndex, newIndex);
                            _bookmarkService.SaveBookmarks();
                        }
                    }
                }
            }
        }

        private void GroupBookmarkItem_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark") &&
                e.Data.GetData("EchoBookmark") is Bookmark sourceBm &&
                sender is FrameworkElement fe && fe.DataContext is Bookmark targetBm &&
                _activeGroupForPopup != null)
            {
                e.Handled = true;

                if (!_activeGroupForPopup.Children.Contains(sourceBm) && !sourceBm.IsGroup)
                {
                    // Remove from top-level or from another group
                    if (Bookmarks.Contains(sourceBm))
                    {
                        Bookmarks.Remove(sourceBm);
                    }
                    else
                    {
                        foreach (var g in Bookmarks.Where(b => b.IsGroup))
                        {
                            if (g.Children.Contains(sourceBm))
                            {
                                g.Children.Remove(sourceBm);
                                break;
                            }
                        }
                    }

                    int targetIndex = _activeGroupForPopup.Children.IndexOf(targetBm);
                    if (targetIndex >= 0)
                    {
                        _activeGroupForPopup.Children.Insert(targetIndex, sourceBm);
                    }
                    else
                    {
                        _activeGroupForPopup.Children.Add(sourceBm);
                    }

                    _bookmarkService.SaveBookmarks();
                }
            }
        }

        private void GroupFlyout_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark"))
            {
                if (e.Data.GetData("EchoBookmark") is Bookmark sourceBm && !sourceBm.IsGroup)
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                }
            }
        }

        private void GroupFlyout_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("EchoBookmark") &&
                e.Data.GetData("EchoBookmark") is Bookmark sourceBm &&
                !sourceBm.IsGroup &&
                _activeGroupForPopup != null)
            {
                e.Handled = true;

                if (!_activeGroupForPopup.Children.Contains(sourceBm))
                {
                    // Remove from top-level or from another group
                    if (Bookmarks.Contains(sourceBm))
                    {
                        Bookmarks.Remove(sourceBm);
                    }
                    else
                    {
                        foreach (var g in Bookmarks.Where(b => b.IsGroup))
                        {
                            if (g.Children.Contains(sourceBm))
                            {
                                g.Children.Remove(sourceBm);
                                break;
                            }
                        }
                    }

                    _activeGroupForPopup.Children.Add(sourceBm);
                    _bookmarkService.SaveBookmarks();
                }
            }
        }

        private void MenuItemAddBookmarkToGroup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem mi && mi.Tag is Bookmark group)
            {
                OpenAddBookmarkDialog(group);
            }
        }

        #endregion

        #endregion
    }
}
