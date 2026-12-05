using System;
using System.Collections.Generic;
using System.Globalization;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// The window of a tool above the bottom bar (ADR 098, stage 2), built in one place for every tool: the catalog with one header row
    /// (its tabs as icons, a magnifier that unfolds the search, the X), the area of tiles under it and a note when it is empty; and the
    /// option column beside it. What a tool shows in them is its own; how they look is decided here and in the classes of
    /// EditorShell.uss.
    /// </summary>
    internal sealed class ToolCatalog
    {
        private const string SidebarOpenPrefKey = "Mapforge.PickerSidebarOpen";
        private const string PageSizePrefKey = "Mapforge.PickerPageSize";

        /// <param name="closeTooltipKey">The tooltip of the X.</param>
        /// <param name="searchTooltipKey">The tooltip and placeholder of the search, or null for a catalog without one.</param>
        /// <param name="scrollingTiles">True for a scrolling area of tiles; false leaves <see cref="Tiles"/> null for pages of the tool's own.</param>
        /// <param name="withFolderSidebar">True to include the collapsible folder tree sidebar and header folder pill.</param>
        /// <param name="withPagination">True to include the compact pagination footer bar.</param>
        public ToolCatalog(
            string closeTooltipKey,
            Action close,
            string searchTooltipKey = null,
            bool scrollingTiles = true,
            bool withFolderSidebar = false,
            bool withPagination = false)
        {
            this.searchTooltipKey = searchTooltipKey;
            Panel = new VisualElement();
            Panel.AddToClassList("tool-panel");
            Panel.AddToClassList("picker-panel");
            var header = new VisualElement();
            header.AddToClassList("picker-header");

            if (withFolderSidebar)
            {
                sidebarOpen = PlayerPrefs.GetInt(SidebarOpenPrefKey, 1) != 0;
                sidebarToggle = new Button(() => SetSidebarOpen(!sidebarOpen));
                LocBindings.TitledTooltip(sidebarToggle, "catalog.folders.toggle", "catalog.folders.toggle.tooltip");
                sidebarToggle.AddToClassList("panel-icon-button");
                sidebarToggle.AddToClassList("picker-sidebar-toggle");
                sidebarToggle.Add(new IconElement("panel-left"));
                header.Add(sidebarToggle);
            }

            Tabs = new VisualElement();
            Tabs.AddToClassList("panel-tabs");
            Tabs.AddToClassList("picker-tabs");
            header.Add(Tabs);

            if (withFolderSidebar)
            {
                folderPill = new Button(() => folderPillClear?.Invoke());
                LocBindings.Tooltip(folderPill, "catalog.folders.clear.tooltip");
                folderPill.AddToClassList("picker-folder-pill");
                folderPill.style.display = DisplayStyle.None;
                folderPillLabel = new Label { pickingMode = PickingMode.Ignore };
                folderPillLabel.AddToClassList("picker-folder-pill-label");
                folderPill.Add(folderPillLabel);
                folderPill.Add(new IconElement("x") { pickingMode = PickingMode.Ignore });
                header.Add(folderPill);
            }

            if (searchTooltipKey != null)
            {
                searchRow = new VisualElement();
                searchRow.AddToClassList("panel-search");
                searchRow.AddToClassList("picker-search");
                Search = new TextField();
                Search.AddToClassList("panel-search-field");
                Search.textEdition.placeholder = Loc.T(searchTooltipKey); // i18n:keys
                // Esc in the field folds the search, before the shell's own Esc, which leaves a focused text field alone.
                Search.RegisterCallback<KeyDownEvent>(evt =>
                {
                    if (evt.keyCode != KeyCode.Escape)
                        return;
                    FoldSearch();
                    evt.StopPropagation();
                }, TrickleDown.TrickleDown);
                searchRow.Add(Search);
                header.Add(searchRow);
                searchToggle = LocBindings.WithTooltip(new Button(), searchTooltipKey); // i18n:keys
                searchToggle.AddToClassList("panel-icon-button");
                searchToggle.Add(new IconElement("search"));
                searchToggle.clicked += () =>
                {
                    if (searchRow.style.display == DisplayStyle.None)
                    {
                        ShowSearch(true);
                        Search.Focus();
                    }
                    else
                        FoldSearch();
                };
                header.Add(searchToggle);
                ShowSearch(false);
            }
            var closeButton = LocBindings.WithTooltip(new Button(close), closeTooltipKey); // i18n:keys
            closeButton.AddToClassList("panel-icon-button");
            closeButton.Add(new IconElement("x"));
            header.Add(closeButton);
            Panel.Add(header);

            VisualElement contentHost = Panel;
            if (withFolderSidebar)
            {
                var body = new VisualElement();
                body.AddToClassList("picker-body");

                sidebar = new ScrollView(ScrollViewMode.Vertical)
                {
                    horizontalScrollerVisibility = ScrollerVisibility.Hidden
                };
                sidebar.AddToClassList("picker-sidebar");
                body.Add(sidebar);

                var content = new VisualElement();
                content.AddToClassList("picker-content");
                body.Add(content);

                Panel.Add(body);
                contentHost = content;
                ApplySidebarState();
            }

            if (scrollingTiles)
            {
                // The scroll bar always shows, so the tiles keep their places whatever the tab holds.
                Tiles = new ScrollView(ScrollViewMode.Vertical)
                {
                    verticalScrollerVisibility = ScrollerVisibility.AlwaysVisible, horizontalScrollerVisibility = ScrollerVisibility.Hidden
                };
                Tiles.AddToClassList("picker-tiles");
                Tiles.contentContainer.AddToClassList("picker-tiles-content");
                contentHost.Add(Tiles);
            }
            Empty = new Label();
            Empty.AddToClassList("panel-info");
            Empty.AddToClassList("picker-empty");
            contentHost.Add(Empty);

            if (withPagination)
            {
                pageSize = CatalogPagination.NormalizePageSize(PlayerPrefs.GetInt(PageSizePrefKey, CatalogPagination.DefaultPageSize));
                BuildPaginationBar(contentHost);
            }
        }

        private readonly string searchTooltipKey;
        private readonly VisualElement searchRow;
        private readonly Button searchToggle;

        private readonly Button sidebarToggle;
        private readonly ScrollView sidebar;
        private readonly Button folderPill;
        private readonly Label folderPillLabel;
        private bool sidebarOpen;
        private string lastSelectedFolder;
        private string lastRootFolder;
        private Action folderPillClear;

        private VisualElement paginationBar;
        private Button pagePrevButton;
        private Button pageNextButton;
        private VisualElement pageSlots;
        private TextField pageJumpInput;
        private Label pageOfLabel;
        private Label pageRangeLabel;
        private Dictionary<int, Button> pageSizeButtons;
        private int pageSize = CatalogPagination.DefaultPageSize;
        private CatalogPageState lastPageState;
        private bool hasPageState;

        /// <summary>The catalog: header, tiles, empty note.</summary>
        public VisualElement Panel { get; }

        /// <summary>The row the tabs stand in; add them with <see cref="AddTab"/>.</summary>
        public VisualElement Tabs { get; }

        /// <summary>The search field, or null without a search.</summary>
        public TextField Search { get; }

        /// <summary>The area of tiles, or null when the tool shows pages of its own.</summary>
        public ScrollView Tiles { get; }

        /// <summary>The note that lies over the tile area while it is empty.</summary>
        public Label Empty { get; }

        /// <summary>True when the collapsible folder sidebar is currently visible.</summary>
        public bool SidebarOpen => sidebarOpen;

        /// <summary>The currently selected page size (24, 48, or 96).</summary>
        public int PageSize => pageSize;

        /// <summary>Fired when the user navigates to a different 1-based page number.</summary>
        public event Action<int> PageSelected;

        /// <summary>Fired when the user switches the page size.</summary>
        public event Action<int> PageSizeChanged;

        /// <summary>Shows or hides the folder sidebar, persisting the user preference unless <paramref name="forcedCompact"/> is true.</summary>
        public void SetSidebarOpen(bool open, bool forcedCompact = false)
        {
            if (sidebar == null)
                return;
            sidebarOpen = open;
            if (!forcedCompact)
                PlayerPrefs.SetInt(SidebarOpenPrefKey, open ? 1 : 0);
            ApplySidebarState();
        }

        /// <summary>Rebuilds the folder sidebar tree from <paramref name="tree"/>.</summary>
        public void RenderFolderTree(
            CatalogFolderTree tree,
            string selectedFolder,
            HashSet<string> expandedFolders,
            Action<string> onSelectFolder,
            Action<string> onToggleExpand,
            Action<CatalogFolderNode> onToggleDlcMark = null)
        {
            if (sidebar == null)
                return;
            sidebar.Clear();
            if (tree == null)
                return;

            var isRootSelected = IsRootFolder(selectedFolder, tree.RootFolder);
            var allRow = new Button();
            allRow.AddToClassList("picker-folder-row");
            allRow.EnableInClassList("picker-folder-row-selected", isRootSelected);
            allRow.style.paddingLeft = 4;

            var allSpacer = new VisualElement { pickingMode = PickingMode.Ignore };
            allSpacer.AddToClassList("picker-folder-spacer");
            allRow.Add(allSpacer);

            var allName = LocBindings.NewLabel("catalog.folders.all");
            allName.pickingMode = PickingMode.Ignore;
            allName.AddToClassList("picker-folder-name");
            allRow.Add(allName);

            var allCount = new Label(tree.TotalItemCount.ToString(CultureInfo.InvariantCulture)) { pickingMode = PickingMode.Ignore };
            allCount.AddToClassList("picker-folder-count");
            allRow.Add(allCount);

            var rootPath = tree.RootFolder;
            allRow.clicked += () => onSelectFolder?.Invoke(rootPath);
            sidebar.Add(allRow);

            var visibleNodes = tree.FlattenVisible(expandedFolders);
            for (var i = 0; i < visibleNodes.Count; i++)
            {
                var node = visibleNodes[i];
                var isSelected = !string.IsNullOrEmpty(selectedFolder)
                    && string.Equals(NormalizeFolderPath(selectedFolder), NormalizeFolderPath(node.Path), StringComparison.OrdinalIgnoreCase);

                var row = new Button();
                row.AddToClassList("picker-folder-row");
                row.EnableInClassList("picker-folder-row-selected", isSelected);
                row.style.paddingLeft = 4 + node.Depth * 12;
                row.tooltip = node.Path;

                Button chevron = null;
                if (node.HasChildren)
                {
                    var isExpanded = IsPathExpanded(expandedFolders, node.Path);
                    chevron = new Button();
                    chevron.AddToClassList("picker-folder-chevron");
                    chevron.Add(new IconElement(isExpanded ? "chevron-down" : "chevron-right"));
                    var togglePath = node.Path;
                    chevron.clicked += () => onToggleExpand?.Invoke(togglePath);
                    row.Add(chevron);
                }
                else
                {
                    var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
                    spacer.AddToClassList("picker-folder-spacer");
                    row.Add(spacer);
                }

                var nameLabel = new Label(node.Name) { pickingMode = PickingMode.Ignore };
                nameLabel.AddToClassList("picker-folder-name");
                row.Add(nameLabel);

                var countLabel = new Label(node.ItemCount.ToString(CultureInfo.InvariantCulture)) { pickingMode = PickingMode.Ignore };
                countLabel.AddToClassList("picker-folder-count");
                row.Add(countLabel);

                Button mark = null;
                if (onToggleDlcMark != null && !node.IsBaseGame)
                {
                    mark = new Button
                    {
                        tooltip = Loc.T(node.IsMarkedDlc ? "objects.folder.unmark" : "objects.folder.mark") // i18n:keys
                    };
                    mark.AddToClassList("panel-icon-button");
                    mark.AddToClassList("dlc-mark-button");
                    mark.EnableInClassList("dlc-mark-on", node.IsMarkedDlc);
                    mark.Add(new IconElement("tag"));
                    var capturedNode = node;
                    mark.clicked += () => onToggleDlcMark(capturedNode);
                    row.Add(mark);
                }

                var selectPath = node.Path;
                row.RegisterCallback<ClickEvent>(evt =>
                {
                    if (IsInside(evt.target, chevron) || IsInside(evt.target, mark))
                        return;
                    onSelectFolder?.Invoke(selectPath);
                });
                sidebar.Add(row);
            }
        }

        /// <summary>Updates the header active-folder pill shown when the sidebar is collapsed and a subfolder is selected.</summary>
        public void UpdateActiveFolderPill(string selectedFolder, string rootFolder, Action onClear)
        {
            lastSelectedFolder = selectedFolder;
            lastRootFolder = rootFolder;
            folderPillClear = onClear;
            RefreshFolderPill();
        }

        /// <summary>Updates the pagination footer controls for <paramref name="state"/>.</summary>
        public void RenderPagination(CatalogPageState state)
        {
            if (paginationBar == null)
                return;
            lastPageState = state;
            hasPageState = true;

            if (state.TotalItems <= 0)
            {
                paginationBar.style.display = DisplayStyle.None;
                return;
            }

            paginationBar.style.display = DisplayStyle.Flex;
            pagePrevButton.SetEnabled(state.CurrentPage > 1);
            pageNextButton.SetEnabled(state.CurrentPage < state.TotalPages);

            pageSlots.Clear();
            var slots = CatalogPagination.PageSlots(state.CurrentPage, state.TotalPages);
            for (var i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot.IsEllipsis)
                {
                    var ellipsis = new Label("\u2026");
                    ellipsis.AddToClassList("picker-page-ellipsis");
                    pageSlots.Add(ellipsis);
                }
                else
                {
                    var targetPage = slot.PageNumber;
                    var button = new Button(() => SelectPage(targetPage))
                    {
                        text = targetPage.ToString(CultureInfo.InvariantCulture)
                    };
                    button.AddToClassList("picker-page-btn");
                    button.EnableInClassList("picker-page-active", targetPage == state.CurrentPage);
                    pageSlots.Add(button);
                }
            }

            pageJumpInput.SetValueWithoutNotify(state.CurrentPage.ToString(CultureInfo.InvariantCulture));
            RefreshPaginationDynamicTexts();
            UpdatePageSizeButtons();
        }

        /// <summary>Refreshes localized chrome strings (sidebar, pagination, search placeholder) after a UI language change.</summary>
        public void RefreshChromeTexts()
        {
            LocBindings.Refresh(Panel);
            if (Search != null && searchTooltipKey != null)
                Search.textEdition.placeholder = Loc.T(searchTooltipKey); // i18n:keys
            if (paginationBar != null && hasPageState && lastPageState.TotalItems > 0)
                RefreshPaginationDynamicTexts();
        }

        private void BuildPaginationBar(VisualElement host)
        {
            paginationBar = new VisualElement();
            paginationBar.AddToClassList("picker-pagination");
            paginationBar.style.display = DisplayStyle.None;

            pagePrevButton = LocBindings.WithTooltip(new Button(() => SelectPage(lastPageState.CurrentPage - 1)), "catalog.page.prev.tooltip");
            pagePrevButton.AddToClassList("picker-page-btn");
            pagePrevButton.Add(new IconElement("chevron-left"));
            paginationBar.Add(pagePrevButton);

            pageSlots = new VisualElement();
            pageSlots.AddToClassList("picker-page-slots");
            paginationBar.Add(pageSlots);

            pageNextButton = LocBindings.WithTooltip(new Button(() => SelectPage(lastPageState.CurrentPage + 1)), "catalog.page.next.tooltip");
            pageNextButton.AddToClassList("picker-page-btn");
            pageNextButton.Add(new IconElement("chevron-right"));
            paginationBar.Add(pageNextButton);

            pageJumpInput = LocBindings.WithTooltip(new TextField(), "catalog.page.jump.tooltip");
            pageJumpInput.AddToClassList("picker-page-input");
            pageJumpInput.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    CommitPageJump();
                    pageJumpInput.Blur();
                    evt.StopPropagation();
                }
                else if (evt.keyCode == KeyCode.Escape)
                {
                    if (hasPageState)
                        pageJumpInput.SetValueWithoutNotify(lastPageState.CurrentPage.ToString(CultureInfo.InvariantCulture));
                    pageJumpInput.Blur();
                    evt.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
            pageJumpInput.RegisterCallback<FocusOutEvent>(_ => CommitPageJump());
            paginationBar.Add(pageJumpInput);

            pageOfLabel = new Label();
            pageOfLabel.AddToClassList("picker-page-of");
            paginationBar.Add(pageOfLabel);

            pageRangeLabel = new Label();
            pageRangeLabel.AddToClassList("picker-page-range");
            paginationBar.Add(pageRangeLabel);

            var sizesGroup = new VisualElement();
            sizesGroup.AddToClassList("picker-page-sizes");
            pageSizeButtons = new Dictionary<int, Button>();
            foreach (var size in CatalogPagination.PageSizes)
            {
                var capturedSize = size;
                var sizeButton = LocBindings.WithTooltip(
                    new Button(() => SetPageSize(capturedSize)) { text = size.ToString(CultureInfo.InvariantCulture) },
                    "catalog.page.size.tooltip");
                sizeButton.AddToClassList("picker-page-size-btn");
                sizeButton.EnableInClassList("picker-page-active", size == pageSize);
                pageSizeButtons[size] = sizeButton;
                sizesGroup.Add(sizeButton);
            }
            paginationBar.Add(sizesGroup);

            host.Add(paginationBar);
        }

        private void ApplySidebarState()
        {
            if (sidebar != null)
                sidebar.style.display = sidebarOpen ? DisplayStyle.Flex : DisplayStyle.None;
            sidebarToggle?.EnableInClassList("picker-sidebar-toggle-on", sidebarOpen);
            RefreshFolderPill();
        }

        private void RefreshFolderPill()
        {
            if (folderPill == null)
                return;
            var isRoot = IsRootFolder(lastSelectedFolder, lastRootFolder);
            var displayName = CatalogFolderTree.DisplayName(lastSelectedFolder);
            var show = !sidebarOpen && !isRoot && !string.IsNullOrEmpty(displayName);
            if (show)
                folderPillLabel.text = displayName;
            folderPill.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void RefreshPaginationDynamicTexts()
        {
            pageOfLabel.text = Loc.T("catalog.page.of", ("total", lastPageState.TotalPages));
            pageRangeLabel.text = Loc.T(
                "catalog.page.range",
                ("from", lastPageState.FirstItemNumber),
                ("to", lastPageState.LastItemNumber),
                ("total", lastPageState.TotalItems));
        }

        private void SelectPage(int requestedPage)
        {
            if (!hasPageState)
                return;
            var clamped = Math.Max(1, Math.Min(lastPageState.TotalPages, requestedPage));
            if (clamped == lastPageState.CurrentPage)
                return;
            PageSelected?.Invoke(clamped);
        }

        private void CommitPageJump()
        {
            if (!hasPageState || pageJumpInput == null)
                return;
            var raw = pageJumpInput.value?.Trim();
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                var clamped = Math.Max(1, Math.Min(lastPageState.TotalPages, parsed));
                pageJumpInput.SetValueWithoutNotify(clamped.ToString(CultureInfo.InvariantCulture));
                if (clamped != lastPageState.CurrentPage)
                    PageSelected?.Invoke(clamped);
                return;
            }
            pageJumpInput.SetValueWithoutNotify(lastPageState.CurrentPage.ToString(CultureInfo.InvariantCulture));
        }

        private void SetPageSize(int requestedSize)
        {
            var normalized = CatalogPagination.NormalizePageSize(requestedSize);
            if (normalized == pageSize)
                return;
            pageSize = normalized;
            PlayerPrefs.SetInt(PageSizePrefKey, pageSize);
            UpdatePageSizeButtons();
            PageSizeChanged?.Invoke(pageSize);
        }

        private void UpdatePageSizeButtons()
        {
            if (pageSizeButtons == null)
                return;
            foreach (var pair in pageSizeButtons)
                pair.Value.EnableInClassList("picker-page-active", pair.Key == pageSize);
        }

        private static bool IsRootFolder(string selectedFolder, string rootFolder)
        {
            var normalizedSelected = NormalizeFolderPath(selectedFolder);
            if (string.IsNullOrEmpty(normalizedSelected))
                return true;
            var normalizedRoot = NormalizeFolderPath(rootFolder);
            return string.Equals(normalizedSelected, normalizedRoot, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPathExpanded(HashSet<string> expandedFolders, string path)
        {
            if (expandedFolders == null || expandedFolders.Count == 0 || string.IsNullOrEmpty(path))
                return false;
            if (expandedFolders.Contains(path))
                return true;
            var normalizedTarget = NormalizeFolderPath(path);
            foreach (var entry in expandedFolders)
            {
                if (string.Equals(NormalizeFolderPath(entry), normalizedTarget, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string NormalizeFolderPath(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().Replace('\\', '/').Trim('/');
        }

        private static bool IsInside(IEventHandler target, VisualElement container)
        {
            return container != null && target is VisualElement element && (element == container || container.Contains(element));
        }

        /// <summary>A tab as an icon; name and description show in its tooltip. The tool marks the open tab with <c>panel-tab-active</c>.</summary>
        public Button AddTab(string icon, string nameKey, string tooltipKey, Action clicked)
        {
            var button = new Button(clicked);
            LocBindings.TitledTooltip(button, nameKey, tooltipKey); // i18n:keys
            button.AddToClassList("panel-tab");
            button.AddToClassList("picker-tab");
            button.AddToClassList("picker-icon-tab");
            button.Add(new IconElement(icon));
            Tabs.Add(button);
            return button;
        }

        /// <summary>True while the search field is unfolded.</summary>
        public bool SearchOpen => searchRow != null && searchRow.style.display != DisplayStyle.None;

        /// <summary>Unfolds or folds the search; for a search set from the command line.</summary>
        public void ShowSearch(bool open)
        {
            if (searchRow == null)
                return;
            searchRow.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            searchToggle.EnableInClassList("picker-search-open", open);
        }

        private void FoldSearch()
        {
            ShowSearch(false);
            Search.value = string.Empty;
            Search.Blur();
        }

        /// <summary>The line a tool's catalog has to say: what the next click does, what is listed, a warning. The shell shows it in the status bar.</summary>
        public event Action<string, bool> HintChanged;

        public void ShowHint(string text, bool warning)
        {
            HintChanged?.Invoke(text, warning);
        }

        /// <summary>
        /// The option column of a tool, without a title: what it holds says what it is for. A scrolling column holds the rows in a
        /// <see cref="ScrollView"/> (add to it as to any element) and grows to the height of the catalog beside it before it scrolls.
        /// </summary>
        /// <param name="scrolling">True for a column that scrolls once its rows are taller than the catalog.</param>
        /// <param name="icons">True for the wider column of <see cref="OptionControls"/> rows: a label, then icons and small fields.</param>
        public static VisualElement Options(bool scrolling = false, bool icons = false)
        {
            VisualElement options = scrolling
                ? new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden }
                : new VisualElement();
            if (scrolling)
                options.AddToClassList("tool-options-scroll");
            options.AddToClassList("tool-panel");
            options.AddToClassList("picker-options");
            if (icons)
                options.AddToClassList("icon-options");
            return options;
        }

        /// <summary>
        /// A tile of the catalog with an icon over its name; its tooltip holds name and explanation. The tool marks the chosen one
        /// with <c>picker-tile-selected</c>.
        /// </summary>
        /// <param name="into">Where the tile goes: a page of the tool's own, or the area of tiles when null.</param>
        /// <param name="captioned">True to show the name under the icon always, not only while the pointer is over the tile.</param>
        public Button AddTile(string icon, string nameKey, string tooltipKey, Action clicked, VisualElement into = null, bool captioned = false)
        {
            var tile = new Button(clicked);
            LocBindings.TitledTooltip(tile, nameKey, tooltipKey); // i18n:keys
            tile.AddToClassList("picker-tile");
            if (captioned)
                tile.AddToClassList("picker-tile-captioned");
            var preview = new VisualElement { pickingMode = PickingMode.Ignore };
            preview.AddToClassList("picker-tile-preview");
            preview.AddToClassList("picker-tile-icon");
            preview.Add(new IconElement(icon));
            tile.Add(preview);
            var name = LocBindings.NewLabel(nameKey); // i18n:keys
            name.pickingMode = PickingMode.Ignore;
            name.AddToClassList("picker-tile-name");
            tile.Add(name);
            (into ?? Tiles.contentContainer).Add(tile);
            return tile;
        }

        /// <summary>
        /// A tile with a picture over its name, for a catalog of things that are told apart by how they look (the ground textures; the
        /// object library draws its own tiles). The name stays visible under the picture; a picture that is not there shows
        /// <paramref name="fallbackIcon"/>. The caller adds the tile and marks the chosen one with <c>picker-tile-selected</c>.
        /// </summary>
        /// <param name="image">The picture, scaled to the tile (up to 128 px is plenty), or null.</param>
        /// <param name="name">The name as text, not a key: it is a file or an item of the map.</param>
        /// <param name="description">The line the tooltip shows under the name, or empty.</param>
        public static Button ImageTile(Texture2D image, string fallbackIcon, string name, string description, Action clicked)
        {
            var tile = new Button(clicked) { tooltip = LocBindings.CardTooltip(name, description) };
            tile.AddToClassList("picker-tile");
            tile.AddToClassList("picker-tile-captioned");
            var preview = new VisualElement { pickingMode = PickingMode.Ignore };
            preview.AddToClassList("picker-tile-preview");
            if (image != null)
                preview.style.backgroundImage = new StyleBackground(image);
            else
            {
                preview.AddToClassList("picker-tile-icon");
                preview.Add(new IconElement(fallbackIcon));
            }
            tile.Add(preview);
            var label = new Label(name) { pickingMode = PickingMode.Ignore };
            label.AddToClassList("picker-tile-name");
            tile.Add(label);
            return tile;
        }
    }
}
