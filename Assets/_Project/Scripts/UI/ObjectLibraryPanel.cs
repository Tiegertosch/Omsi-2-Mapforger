using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// The panels of the Objects tool, laid out like the road menu (ADR 029, ADR 030): on the left the options, beside them
    /// the picker with tabs for the objects this map uses, the user's favourites, the library by folder and the kinds of
    /// object (buildings, trees, junctions, signs, stops, lights, rail, other), a search across all of them and a tile per
    /// object with a preview the object renderer draws from the model. A click on an object reports it so placing can start; the panel stays open for the next one. Favourites
    /// are a user preference, kept across maps and sessions. Objects of a DLC carry a tag and can be hidden, so maps for
    /// everyone use only the base game and freeware; folders of add-ons bought outside Steam can be marked as DLC by hand.
    /// </summary>
    internal sealed class ObjectLibraryPanel : VisualElement
    {
        private enum Tab { InMap, Favorites, Library, Category }

        /// <summary>At most this many tiles are built at once; a last tile shows more.</summary>
        private const int PageSize = 120;

        /// <summary>The list follows the search field this long after the last key, so typing does not sort a large library per letter.</summary>
        private const int SearchDelayMilliseconds = 150;

        private const string FavoritesKey = "Mapforge.ObjectFavorites";
        private const string RandomHeadingKey = "Mapforge.RandomHeading";
        private const string DlcFoldersKey = "Mapforge.DlcFolders";
        private const string RootFolder = "Sceneryobjects";

        private sealed class Entry
        {
            public bool IsFolder;
            public string Path;
            public string Name;
            public bool IsDlc;

            /// <summary>A folder the user marked as DLC, or an object below one.</summary>
            public bool IsMarked;

            /// <summary>A folder whose objects all come with the base game; every player has them, so it cannot be marked as DLC.</summary>
            public bool IsBaseGame;

            public int Count;
        }

        private readonly List<Entry> entries = new List<Entry>();
        private readonly Dictionary<Button, KeyValuePair<Tab, OmsiObjectCategory>> tabButtons = new Dictionary<Button, KeyValuePair<Tab, OmsiObjectCategory>>();
        private readonly HashSet<string> favorites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly SortedSet<string> dlcFolders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly TextField search;
        private readonly VisualElement folderBar;
        private readonly Label folderLabel;
        private readonly ScrollView tiles;
        private readonly Label emptyLabel;
        private string hint;
        private bool hintWarning;
        private readonly ToolCatalog catalog;
        private bool hideDlc;
        private readonly TextField headingField;
        private readonly Toggle randomHeading;
        private readonly VisualElement headingRow;
        private readonly Label placeLabel;
        private readonly Button singleButton;
        private readonly Button rowButton;
        private bool rowMode;
        private string rowPlan;
        private bool rowPlanWarning;
        private readonly Dictionary<string, VisualElement> tileByPath = new Dictionary<string, VisualElement>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> previewRequested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private IVisualElementScheduledItem searchRefresh;

        private IReadOnlyList<string> library;
        private IReadOnlyDictionary<string, List<string>> objectGroups = new Dictionary<string, List<string>>();
        private IReadOnlyDictionary<string, OmsiObjectCategory> categories = new Dictionary<string, OmsiObjectCategory>();
        private OmsiContentOrigins origins;
        private IReadOnlyDictionary<string, int> used = new Dictionary<string, int>();
        private Tab tab = Tab.InMap;
        private OmsiObjectCategory category = OmsiObjectCategory.Buildings;
        private string folder = RootFolder;
        private string chosen;
        private int shownPages = 1;

        // The options column beside the picker: for placing objects, or another tool's, such as the row tool's.
        private readonly VisualElement placingOptions;
        private VisualElement shownOptions;
        private string otherChosenHint;
        private string otherIdleHint;

        public ObjectLibraryPanel()
        {
            AddToClassList("picker-tool");
            // The row is as tall as its tallest panel and the shorter ones stand at its bottom: the empty part above them must not catch clicks meant for the map.
            pickingMode = PickingMode.Ignore;
            LoadFavorites();
            LoadDlcFolders();

            // The options on the left.
            // The options scroll once they are taller than the panels of the bar may be (ADR 098, 210 px).
            var options = ToolCatalog.Options(scrolling: true, icons: true);
            // What to do with a chosen object: put it down singly, or lay a row of it along a road (ADR 098, M4).
            var placeRow = OptionControls.Row(options, "objects.place");
            placeLabel = placeRow.Q<Label>();
            placeLabel.tooltip = Loc.T("objects.hint");
            var places = OptionControls.Group(placeRow);
            singleButton = OptionControls.Choice(places, "box", "objects.place.single", "objects.place.single.tooltip", () => PlaceModeChosen?.Invoke(false));
            rowButton = OptionControls.Choice(places, "fence", "objects.place.row", "objects.place.row.tooltip", () => PlaceModeChosen?.Invoke(true));
            singleButton.AddToClassList("panel-tab-active");

            headingRow = OptionControls.Row(options, "objects.heading");
            headingField = OptionControls.Value(headingRow, "compass", "0", "°", "objects.heading", "objects.heading.tooltip");
            headingField.RegisterValueChangedCallback(evt =>
            {
                if (double.TryParse(evt.newValue.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var heading) && !double.IsInfinity(heading))
                    HeadingChanged?.Invoke(heading);
            });
            randomHeading = OptionControls.Switch(headingRow, "shuffle", "objects.random_heading", "objects.random_heading.tooltip", PlayerPrefs.GetInt(RandomHeadingKey, 0) != 0);
            randomHeading.RegisterValueChangedCallback(evt =>
            {
                PlayerPrefs.SetInt(RandomHeadingKey, evt.newValue ? 1 : 0);
                PlayerPrefs.Save();
                RandomHeadingChanged?.Invoke(evt.newValue);
            });
            RowOptions = new RowToolOptions();
            RowOptions.style.display = DisplayStyle.None;
            RowOptions.PlanChanged += (text, problem) =>
            {
                rowPlan = text;
                rowPlanWarning = problem;
                if (rowMode)
                    UpdateInfo();
            };
            options.Add(RowOptions);
            Add(options);
            placingOptions = options;
            shownOptions = options;

            // The catalog beside them.
            catalog = new ToolCatalog("objects.close.tooltip", () => CloseRequested?.Invoke(), "objects.search");
            AddTab(Tab.InMap, OmsiObjectCategory.Other, "map-pin", "objects.tab.in_map", "objects.tab.in_map.tooltip");
            AddTab(Tab.Favorites, OmsiObjectCategory.Other, "star", "objects.tab.favorites", "objects.tab.favorites.tooltip");
            AddTab(Tab.Library, OmsiObjectCategory.Other, "library", "objects.tab.library", "objects.tab.library.tooltip");
            foreach (OmsiObjectCategory each in Enum.GetValues(typeof(OmsiObjectCategory)))
                AddTab(Tab.Category, each, CategoryIcon(each), CategoryTexts.ObjectNameKey(each), CategoryTexts.ObjectTooltipKey(each));
            search = catalog.Search;
            search.RegisterValueChangedCallback(_ =>
            {
                shownPages = 1;
                searchRefresh?.Pause();
                searchRefresh = schedule.Execute(Refresh).StartingIn(SearchDelayMilliseconds);
            });
            tiles = catalog.Tiles;
            tiles.verticalScroller.valueChanged += _ => RequestVisiblePreviews();
            tiles.RegisterCallback<GeometryChangedEvent>(_ => RequestVisiblePreviews());
            tiles.contentContainer.RegisterCallback<GeometryChangedEvent>(_ => RequestVisiblePreviews());
            emptyLabel = catalog.Empty;

            folderBar = new VisualElement();
            folderBar.AddToClassList("panel-folder-bar");
            var back = LocBindings.WithTooltip(new Button(GoUp), "objects.up.tooltip");
            back.AddToClassList("panel-icon-button");
            back.Add(new IconElement("chevron-left"));
            folderBar.Add(back);
            folderLabel = new Label();
            folderLabel.AddToClassList("panel-folder-label");
            folderBar.Add(folderLabel);
            // Between the header and the tiles.
            catalog.Panel.Insert(1, folderBar);
            Add(catalog.Panel);

            ShowTab(Tab.InMap, OmsiObjectCategory.Buildings);
        }

        /// <summary>
        /// Shows another tool's options beside the picker, such as the row tool's, with what to do with a chosen object;
        /// null brings back the options for placing objects. <paramref name="idleHint"/> ends the line above the list while nothing is
        /// chosen, in place of the one about placing.
        /// </summary>
        public void UseOptions(VisualElement options, string chosenHint, string idleHint = null)
        {
            var wanted = options ?? placingOptions;
            if (!ReferenceEquals(wanted, shownOptions))
            {
                Remove(shownOptions);
                Insert(0, wanted);
                shownOptions = wanted;
            }
            otherChosenHint = options == null ? null : chosenHint;
            otherIdleHint = options == null ? null : idleHint;
            UpdateInfo();
        }

        /// <summary>An object was clicked; placing it can start.</summary>
        public event Action<string> ObjectChosen;

        public event Action CloseRequested;

        /// <summary>The user chose what to do with an object: true to lay rows along a road, false to place single objects.</summary>
        public event Action<bool> PlaceModeChosen;

        /// <summary>The options of the rows, shown in place of the heading while the window is in Row mode.</summary>
        public RowToolOptions RowOptions { get; }

        /// <summary>True while the window is in Row mode.</summary>
        public bool IsRowMode => rowMode;

        /// <summary>
        /// Switches between placing single objects and laying rows: the option column shows the one's options, and the line of the status
        /// bar follows the plan of the next row while it is on.
        /// </summary>
        public void ShowMode(bool row)
        {
            rowMode = row;
            singleButton.EnableInClassList("panel-tab-active", !row);
            rowButton.EnableInClassList("panel-tab-active", row);
            headingRow.style.display = row ? DisplayStyle.None : DisplayStyle.Flex;
            RowOptions.style.display = row ? DisplayStyle.Flex : DisplayStyle.None;
            placeLabel.tooltip = Loc.T(row ? "rows.hint" : "objects.hint"); // i18n:keys
            if (!row)
                rowPlan = null;
            UpdateInfo();
        }

        /// <summary>Rows need the whole map; where only objects can be edited the choice is dimmed, and a click says why in the status bar.</summary>
        public void SetRowAllowed(bool allowed)
        {
            rowButton.EnableInClassList("option-icon-locked", !allowed);
        }

        /// <summary>Highlights the tile of an object as chosen without reporting it, such as the object that was being placed when rows were chosen.</summary>
        public void MarkChosen(string path)
        {
            if (chosen != null && tileByPath.TryGetValue(chosen, out var previous))
                previous.RemoveFromClassList("picker-tile-selected");
            chosen = path;
            if (path != null && tileByPath.TryGetValue(path, out var tile))
                tile.AddToClassList("picker-tile-selected");
            UpdateInfo();
        }

        /// <summary>The line about the list or the chosen object changed; the shell shows it in the status bar, a warning in its colour.</summary>
        public event Action<string, bool> HintChanged
        {
            add => catalog.HintChanged += value;
            remove => catalog.HintChanged -= value;
        }

        /// <summary>A tile shows an object whose preview is not drawn yet; the shell has the object renderer draw it.</summary>
        public event Action<string> PreviewRequested;

        /// <summary>The user typed a heading for the next object.</summary>
        public event Action<double> HeadingChanged;

        /// <summary>Whether each object put down gets a random heading of its own.</summary>
        public bool RandomHeading => randomHeading.value;

        /// <summary>Ticks or clears the option without storing it, for a run started from the command line.</summary>
        public void SetRandomHeadingQuietly(bool on)
        {
            randomHeading.SetValueWithoutNotify(on);
        }

        /// <summary>The user ticked or cleared the random heading.</summary>
        public event Action<bool> RandomHeadingChanged;

        /// <summary>
        /// The objects to offer: the installation's catalog with every .sco below Sceneryobjects, their groups, kinds, origins
        /// and previews, or null while the installation is still being listed, and how often this map uses each object.
        /// Objects of the map join the library even if their file is missing. Applies the user's DLC marks to the origins.
        /// </summary>
        public void SetCatalog(OmsiInstallationCatalog catalog, IReadOnlyDictionary<string, int> usedCounts)
        {
            library = catalog?.Objects;
            used = usedCounts ?? new Dictionary<string, int>();
            origins = catalog?.Origins;
            origins?.SetMarkedFolders(dlcFolders);
            objectGroups = catalog?.Groups ?? new Dictionary<string, List<string>>();
            categories = catalog?.Categories ?? new Dictionary<string, OmsiObjectCategory>();
            Refresh();
        }

        /// <summary>
        /// Whether objects of a DLC leave every list but the map's own (File › Settings, ADR 098 stage 2); the setting holds for
        /// roads as well.
        /// </summary>
        public bool HideDlc
        {
            get => hideDlc;
            set
            {
                if (hideDlc == value)
                    return;
                hideDlc = value;
                Refresh();
            }
        }

        /// <summary>The language changed: what the panel wrote from the language files is written again.</summary>
        public void RefreshTexts()
        {
            search.textEdition.placeholder = Loc.T("objects.search");
            placeLabel.tooltip = Loc.T(rowMode ? "rows.hint" : "objects.hint"); // i18n:keys
            Refresh();
        }

        /// <summary>
        /// A preview the object renderer drew; null when the object has no model. The renderer keeps the images, the panel
        /// only shows them on the tiles it has built.
        /// </summary>
        public void SetPreview(string assetPath, Texture2D image)
        {
            if (tileByPath.TryGetValue(assetPath, out var tile))
                ShowImage(tile, image);
        }

        /// <summary>True while a tile of this object is built; the renderer keeps the previews of such objects in memory.</summary>
        public bool ShowsPreview(string assetPath)
        {
            return assetPath != null && tileByPath.ContainsKey(assetPath);
        }

        /// <summary>Shows the heading the next object is placed with, such as after R turned it.</summary>
        public void ShowHeading(double heading)
        {
            headingField.SetValueWithoutNotify(heading.ToString("0.#", CultureInfo.InvariantCulture));
        }

        /// <summary>Placing ended; no object is highlighted any more.</summary>
        public void ClearChosen()
        {
            if (chosen != null && tileByPath.TryGetValue(chosen, out var tile))
                tile.RemoveFromClassList("picker-tile-selected");
            chosen = null;
            UpdateInfo();
        }

        /// <summary>Puts the cursor in the search while it is unfolded; a folded search takes no keys, so the map's shortcuts keep working.</summary>
        public void FocusSearch()
        {
            if (catalog.SearchOpen)
                search.Focus();
        }

        /// <summary>
        /// Opens a tab by name (inmap, favorites, library or the name of a kind such as Trees) with a folder of the library
        /// and search terms, so a check from the command line can show a state without clicks. Unknown names are ignored.
        /// </summary>
        public void ShowState(string tabName, string location, string searchText)
        {
            var kind = tab;
            var each = category;
            if (tabName != null)
            {
                if (Enum.TryParse<Tab>(tabName, true, out var named) && named != Tab.Category)
                    kind = named;
                foreach (OmsiObjectCategory candidate in Enum.GetValues(typeof(OmsiObjectCategory)))
                    if (string.Equals(OmsiObjectCategories.Name(candidate), tabName, StringComparison.OrdinalIgnoreCase))
                    {
                        kind = Tab.Category;
                        each = candidate;
                    }
            }
            if (!string.IsNullOrEmpty(location))
                folder = location.Replace('/', Path.DirectorySeparatorChar);
            if (searchText != null)
            {
                search.SetValueWithoutNotify(searchText);
                catalog.ShowSearch(searchText.Length > 0);
            }
            ShowTab(kind, each);
        }

        private void AddTab(Tab kind, OmsiObjectCategory each, string icon, string textKey, string tooltipKey)
        {
            var button = catalog.AddTab(icon, textKey, tooltipKey, () =>
            {
                search.SetValueWithoutNotify(string.Empty);
                ShowTab(kind, each);
            });
            tabButtons.Add(button, new KeyValuePair<Tab, OmsiObjectCategory>(kind, each));
        }

        private static string CategoryIcon(OmsiObjectCategory category)
        {
            switch (category)
            {
                case OmsiObjectCategory.Buildings: return "building-2";
                case OmsiObjectCategory.Trees: return "tree-deciduous";
                case OmsiObjectCategory.Junctions: return "cross";
                case OmsiObjectCategory.Signs: return "signpost";
                case OmsiObjectCategory.Stops: return "bus-front";
                case OmsiObjectCategory.Lights: return "lightbulb";
                case OmsiObjectCategory.Rail: return "train-track";
                default: return "ellipsis";
            }
        }

        private void ShowTab(Tab kind, OmsiObjectCategory each)
        {
            tab = kind;
            category = each;
            shownPages = 1;
            Refresh();
        }

        private void GoUp()
        {
            var parent = Path.GetDirectoryName(folder);
            folder = string.IsNullOrEmpty(parent) ? RootFolder : parent;
            shownPages = 1;
            Refresh();
        }

        private bool IsDlc(string path)
        {
            return origins != null && origins.Of(path) == OmsiContentOrigin.Dlc;
        }

        private bool IsBaseGame(string path)
        {
            return origins != null && origins.Of(path) == OmsiContentOrigin.BaseGame;
        }

        /// <summary>DLC objects leave every tab but the map's own list while the toggle is on.</summary>
        private bool Hidden(string path)
        {
            return hideDlc && tab != Tab.InMap && IsDlc(path);
        }

        /// <summary>Rebuilds the tiles for the tab, folder and search terms.</summary>
        private void Refresh()
        {
            entries.Clear();
            var terms = (search.value ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var browsing = tab == Tab.Library && terms.Length == 0;
            foreach (var pair in tabButtons)
                pair.Key.EnableInClassList("panel-tab-active", terms.Length == 0 && pair.Value.Key == tab && (tab != Tab.Category || pair.Value.Value == category));
            folderBar.style.display = browsing && !string.Equals(folder, RootFolder, StringComparison.OrdinalIgnoreCase) ? DisplayStyle.Flex : DisplayStyle.None;
            folderLabel.text = folder.Replace(Path.DirectorySeparatorChar.ToString(), "  ›  ");

            if (browsing)
                ListFolder();
            else
            {
                var candidates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                if (terms.Length > 0 || tab == Tab.Library)
                {
                    if (library != null)
                        candidates.UnionWith(library);
                    candidates.UnionWith(used.Keys);
                }
                else if (tab == Tab.InMap)
                    candidates.UnionWith(used.Keys);
                else if (tab == Tab.Favorites)
                    candidates.UnionWith(favorites);
                else if (library != null)
                    foreach (var path in library)
                        if (categories.TryGetValue(path, out var each) && each == category)
                            candidates.Add(path);
                var ordered = new List<string>(candidates);
                // The map's objects come most used first; elsewhere objects follow their names, whatever folder they come from.
                if (tab == Tab.InMap && terms.Length == 0)
                    ordered.Sort((first, second) => Uses(second).CompareTo(Uses(first)));
                else
                    ordered.Sort((first, second) =>
                    {
                        var order = string.Compare(Path.GetFileName(first), Path.GetFileName(second), StringComparison.OrdinalIgnoreCase);
                        return order != 0 ? order : string.Compare(first, second, StringComparison.OrdinalIgnoreCase);
                    });
                foreach (var candidate in ordered)
                    if ((terms.Length == 0 || Matches(candidate, terms) || GroupsMatch(candidate, terms)) && !Hidden(candidate))
                        entries.Add(ObjectEntry(candidate));
            }
            BuildTiles();
            UpdateInfo();
        }

        private int Uses(string path)
        {
            return used.TryGetValue(path, out var count) ? count : 0;
        }

        /// <summary>The subfolders and objects directly in the current folder, folders first.</summary>
        private void ListFolder()
        {
            var prefix = folder + Path.DirectorySeparatorChar;
            var subfolders = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var objects = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            // Subfolders with at least one object that does not come with the base game; only these can be marked as DLC.
            var withOwnContent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Visit(string path)
            {
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || Hidden(path))
                    return;
                var rest = path.Substring(prefix.Length);
                var separator = rest.IndexOf(Path.DirectorySeparatorChar);
                if (separator < 0)
                {
                    objects.Add(path);
                    return;
                }
                var name = rest.Substring(0, separator);
                subfolders.TryGetValue(name, out var count);
                subfolders[name] = count + 1;
                if (!IsBaseGame(path))
                    withOwnContent.Add(name);
            }
            if (library != null)
                foreach (var path in library)
                    Visit(path);
            // Objects of the map whose file the installation lacks still show, but none counts twice.
            foreach (var path in used.Keys)
                if (library == null || !ContainsPath(library, path))
                    Visit(path);

            foreach (var pair in subfolders)
            {
                var path = prefix + pair.Key;
                var baseGame = !withOwnContent.Contains(pair.Key);
                // A mark on a base game folder changes nothing, since the base game wins; it is not shown either.
                var marked = !baseGame && IsMarkedFolder(path);
                entries.Add(new Entry { IsFolder = true, Path = path, Name = pair.Key, Count = pair.Value, IsDlc = marked, IsMarked = marked, IsBaseGame = baseGame });
            }
            foreach (var path in objects)
                entries.Add(ObjectEntry(path));
        }

        /// <summary>True when every search term appears in the object's path or one of its groups.</summary>
        private bool GroupsMatch(string path, string[] terms)
        {
            if (!objectGroups.TryGetValue(path, out var names))
                return false;
            return Matches(path + "\n" + string.Join("\n", names), terms);
        }

        private static bool ContainsPath(IReadOnlyList<string> paths, string path)
        {
            // The library is sorted case-insensitively by the scan.
            var low = 0;
            var high = paths.Count - 1;
            while (low <= high)
            {
                var middle = (low + high) / 2;
                var order = string.Compare(paths[middle], path, StringComparison.OrdinalIgnoreCase);
                if (order == 0)
                    return true;
                if (order < 0)
                    low = middle + 1;
                else
                    high = middle - 1;
            }
            return false;
        }

        private Entry ObjectEntry(string path)
        {
            return new Entry
            {
                Path = path, Name = Path.GetFileNameWithoutExtension(path), Count = Uses(path), IsDlc = IsDlc(path),
                IsMarked = origins != null && origins.IsMarkedByHand(path)
            };
        }

        /// <summary>Builds the tiles of the current entries, a page at a time.</summary>
        private void BuildTiles()
        {
            tiles.Clear();
            tileByPath.Clear();
            previewRequested.Clear();
            AddTiles(0);
            emptyLabel.style.display = entries.Count > 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        /// <summary>
        /// Adds the tiles from an entry on up to the pages shown, and a last tile for the next page. That tile only adds
        /// its page: the tiles before it stay as they are, so a long list is not built again with every page.
        /// </summary>
        private void AddTiles(int from)
        {
            var limit = Math.Min(entries.Count, PageSize * shownPages);
            for (var index = from; index < limit; index++)
                tiles.Add(entries[index].IsFolder ? FolderTile(entries[index]) : ObjectTile(entries[index]));
            if (limit < entries.Count)
            {
                Button more = null;
                more = new Button(() =>
                {
                    more.RemoveFromHierarchy();
                    shownPages++;
                    AddTiles(limit);
                }) { text = Loc.T("objects.more", ("n", Math.Min(PageSize, entries.Count - limit)), ("total", entries.Count - limit)), tooltip = Loc.T("objects.more.tooltip") };
                more.AddToClassList("picker-tile");
                more.AddToClassList("picker-more");
                tiles.Add(more);
            }
            schedule.Execute(RequestVisiblePreviews);
        }

        /// <summary>Requests previews only for tiles near the visible viewport, or the first 24 before layout completes.</summary>
        private void RequestVisiblePreviews()
        {
            if (tileByPath.Count == 0)
                return;
            var viewport = tiles.contentViewport.worldBound;
            if (viewport.height <= 0f)
            {
                var count = 0;
                foreach (var pair in tileByPath)
                {
                    if (count++ >= 24)
                        break;
                    if (previewRequested.Add(pair.Key))
                        PreviewRequested?.Invoke(pair.Key);
                }
                return;
            }
            viewport.yMin -= 150f;
            viewport.yMax += 150f;
            foreach (var pair in tileByPath)
            {
                var bound = pair.Value.worldBound;
                if (bound.width <= 0f && bound.height <= 0f)
                    continue;
                if (!bound.Overlaps(viewport))
                    continue;
                if (previewRequested.Add(pair.Key))
                    PreviewRequested?.Invoke(pair.Key);
            }
        }

        private VisualElement ObjectTile(Entry entry)
        {
            var path = entry.Path;
            var tile = new VisualElement
            {
                tooltip = LocBindings.CardTooltip(entry.Name,
                    objectGroups.TryGetValue(path, out var names) ? Loc.T("objects.tile.groups", ("path", path), ("groups", string.Join(", ", names))) : path)
            };
            tile.AddToClassList("picker-tile");
            tile.AddToClassList("object-tile");
            if (string.Equals(path, chosen, StringComparison.OrdinalIgnoreCase))
                tile.AddToClassList("picker-tile-selected");
            var preview = new VisualElement { name = "preview", pickingMode = PickingMode.Ignore };
            preview.AddToClassList("picker-tile-preview");
            preview.AddToClassList("object-tile-preview");
            tile.Add(preview);
            // Registered first: a preview kept from before arrives while the request is still being made.
            tileByPath[path] = tile;
            // Until the renderer has drawn it, a spinner shows that something is happening.
            var spinner = new SpinnerElement { name = "spinner" };
            spinner.AddToClassList("object-tile-spinner");
            preview.Add(spinner);
            var name = new Label(entry.Name) { pickingMode = PickingMode.Ignore };
            name.AddToClassList("picker-tile-name");
            tile.Add(name);
            if (entry.Count > 0)
            {
                var count = new Label(entry.Count.ToString(CultureInfo.InvariantCulture)) { tooltip = Loc.T("objects.tile.count", ("count", entry.Count)) };
                count.AddToClassList("picker-tile-count");
                tile.Add(count);
            }
            if (entry.IsDlc)
            {
                var tag = new Label(Loc.T("objects.dlc"))
                {
                    tooltip = Loc.T(entry.IsMarked ? "objects.dlc.tooltip_marked" : "objects.dlc.tooltip") // i18n:keys
                };
                tag.AddToClassList("picker-tile-tag");
                tile.Add(tag);
            }
            var star = new Button { name = "star" };
            star.AddToClassList("panel-icon-button");
            star.AddToClassList("favorite-button");
            star.AddToClassList("picker-tile-star");
            ShowFavorite(star, favorites.Contains(path));
            star.Add(new IconElement("star"));
            star.clicked += () => ToggleFavorite(path);
            tile.Add(star);
            tile.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.target is VisualElement target && (target == star || star.Contains(target)))
                    return;
                Choose(path);
            });
            tileByPath[path] = tile;
            return tile;
        }

        private VisualElement FolderTile(Entry entry)
        {
            var tile = new VisualElement
            {
                tooltip = Loc.T("objects.folder.tooltip", ("name", entry.Name), ("baseGame", entry.IsBaseGame ? "yes" : "no"))
            };
            tile.AddToClassList("picker-tile");
            tile.AddToClassList("object-tile");
            var preview = new VisualElement { pickingMode = PickingMode.Ignore };
            preview.AddToClassList("picker-tile-preview");
            preview.AddToClassList("object-tile-preview");
            preview.AddToClassList("object-folder-preview");
            var icon = new IconElement("folder") { pickingMode = PickingMode.Ignore };
            icon.AddToClassList("object-tile-icon");
            preview.Add(icon);
            var count = new Label(Loc.T("objects.folder.count", ("count", entry.Count))) { pickingMode = PickingMode.Ignore };
            count.AddToClassList("object-folder-count");
            preview.Add(count);
            tile.Add(preview);
            var name = new Label(entry.Name) { pickingMode = PickingMode.Ignore };
            name.AddToClassList("picker-tile-name");
            tile.Add(name);
            if (entry.IsDlc)
            {
                var tag = new Label(Loc.T("objects.dlc")) { tooltip = Loc.T("objects.folder.dlc_tooltip") };
                tag.AddToClassList("picker-tile-tag");
                tile.Add(tag);
            }
            // Folders can be marked as DLC, for add-ons bought outside Steam that look like user content otherwise.
            Button mark = null;
            if (!entry.IsBaseGame)
            {
                mark = new Button
                {
                    tooltip = Loc.T(entry.IsMarked ? "objects.folder.unmark" : "objects.folder.mark") // i18n:keys
                };
                mark.AddToClassList("panel-icon-button");
                mark.AddToClassList("dlc-mark-button");
                mark.AddToClassList("picker-tile-star");
                mark.EnableInClassList("dlc-mark-on", entry.IsMarked);
                mark.Add(new IconElement("tag"));
                var path = entry.Path;
                mark.clicked += () => ToggleDlcFolder(path);
                tile.Add(mark);
            }
            tile.RegisterCallback<ClickEvent>(evt =>
            {
                if (mark != null && evt.target is VisualElement target && (target == mark || mark.Contains(target)))
                    return;
                folder = entry.Path;
                shownPages = 1;
                Refresh();
            });
            return tile;
        }

        /// <summary>Shows a drawn preview on a tile, or a box for an object without a model to draw.</summary>
        private static void ShowImage(VisualElement tile, Texture2D image)
        {
            var preview = tile.Q<VisualElement>("preview");
            tile.Q<SpinnerElement>("spinner")?.RemoveFromHierarchy();
            if (image != null)
            {
                preview.style.backgroundImage = new StyleBackground(image);
                return;
            }
            if (preview.Q<IconElement>("icon") != null)
                return;
            var icon = new IconElement("box") { name = "icon", tooltip = Loc.T("objects.no_preview") };
            icon.AddToClassList("object-tile-icon");
            preview.Add(icon);
        }

        private void Choose(string path)
        {
            if (chosen != null && tileByPath.TryGetValue(chosen, out var previous))
                previous.RemoveFromClassList("picker-tile-selected");
            chosen = path;
            if (tileByPath.TryGetValue(path, out var tile))
                tile.AddToClassList("picker-tile-selected");
            UpdateInfo();
            ObjectChosen?.Invoke(path);
        }

        /// <summary>How many objects of the map, and how many placements of them, belong to a DLC.</summary>
        private bool DlcUse(out int kinds, out int placements)
        {
            kinds = 0;
            placements = 0;
            foreach (var pair in used)
            {
                if (!IsDlc(pair.Key))
                    continue;
                kinds++;
                placements += pair.Value;
            }
            return kinds > 0;
        }

        private static bool Matches(string path, string[] terms)
        {
            foreach (var term in terms)
                if (path.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            return true;
        }

        private void UpdateInfo()
        {
            var folderCount = entries.FindAll(entry => entry.IsFolder).Count;
            var objectCount = entries.Count - folderCount;
            var usesDlc = DlcUse(out var kinds, out var placements);
            var dlcWarning = chosen == null && tab == Tab.InMap && usesDlc;
            var planned = rowMode && rowPlan != null;
            var text = planned ? rowPlan : chosen != null ? Path.GetFileNameWithoutExtension(chosen) + ": " + (otherChosenHint ?? Loc.T("objects.hint.chosen"))
                : dlcWarning ? Loc.T("objects.dlc_warning", ("kinds", kinds), ("placements", placements))
                : Loc.T("objects.info", ("folders", folderCount), ("objects", objectCount), ("hasHint", otherIdleHint != null ? "yes" : "no"), ("hint", otherIdleHint ?? string.Empty));
            var warning = planned ? rowPlanWarning : dlcWarning;
            if (text != hint || warning != hintWarning)
            {
                hint = text;
                hintWarning = warning;
                catalog.ShowHint(text, warning);
            }
            emptyLabel.text = Loc.T(library == null && tab != Tab.InMap ? "objects.empty.listing" // i18n:keys
                : tab == Tab.Favorites && favorites.Count == 0 ? "objects.empty.favorites"
                : tab == Tab.InMap && used.Count == 0 ? "objects.empty.in_map"
                : "objects.empty.none"); // i18n:keys
            // Only where a folder left out can be why the list is empty: a search and the lists of the installation, not the map's own
            // objects and the favourites.
            if (foldersLeftOut > 0 && library != null && (!string.IsNullOrWhiteSpace(search.value) || tab != Tab.InMap && tab != Tab.Favorites))
                emptyLabel.text += "\n" + Loc.T("contentfolders.left_out", ("count", foldersLeftOut));
        }

        private int foldersLeftOut;

        /// <summary>How many object folders the listing leaves out; the empty note says so, as an empty list could be just that.</summary>
        public int FoldersLeftOut
        {
            get => foldersLeftOut;
            set
            {
                if (foldersLeftOut == value)
                    return;
                foldersLeftOut = value;
                UpdateInfo();
            }
        }

        /// <summary>True when the element is the unfolded search field or a part of it.</summary>
        public bool SearchHolds(VisualElement element)
        {
            return catalog.SearchOpen && element != null && (element == search || search.Contains(element));
        }

        private static void ShowFavorite(Button star, bool favorite)
        {
            star.tooltip = Loc.T(favorite ? "objects.favorite.remove" : "objects.favorite.add"); // i18n:keys
            star.EnableInClassList("favorite-on", favorite);
        }

        private void ToggleFavorite(string path)
        {
            if (!favorites.Remove(path))
                favorites.Add(path);
            SaveFavorites();
            // Only the list of favourites changes with a star; elsewhere the tile shows it and the list stays as it is.
            var listsFavorites = tab == Tab.Favorites && string.IsNullOrWhiteSpace(search.value);
            if (listsFavorites || !tileByPath.TryGetValue(path, out var tile))
                Refresh();
            else
                ShowFavorite(tile.Q<Button>("star"), favorites.Contains(path));
        }

        private bool IsMarkedFolder(string path)
        {
            if (dlcFolders.Contains(path))
                return true;
            foreach (var folderPath in dlcFolders)
                if (path.StartsWith(folderPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private void ToggleDlcFolder(string path)
        {
            if (!dlcFolders.Remove(path))
                dlcFolders.Add(path);
            PlayerPrefs.SetString(DlcFoldersKey, string.Join("\n", dlcFolders));
            PlayerPrefs.Save();
            origins?.SetMarkedFolders(dlcFolders);
            Refresh();
        }

        private void LoadDlcFolders()
        {
            dlcFolders.Clear();
            var stored = PlayerPrefs.GetString(DlcFoldersKey, string.Empty);
            foreach (var path in stored.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                dlcFolders.Add(path);
        }

        private void LoadFavorites()
        {
            favorites.Clear();
            var stored = PlayerPrefs.GetString(FavoritesKey, string.Empty);
            foreach (var path in stored.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                favorites.Add(path);
        }

        private void SaveFavorites()
        {
            PlayerPrefs.SetString(FavoritesKey, string.Join("\n", favorites));
            PlayerPrefs.Save();
        }
    }
}
