using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Opening a map reads its files on a worker thread, so the window keeps answering while a large map comes from a
    /// hard disk; the views take it over once it is read. Reading the open map again, as after an undo or a tile change,
    /// stays immediate, as its callers go on with the new summary and its files were just read.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        /// <summary>A map read from its files, before the views show it.</summary>
        private sealed class MapReading
        {
            public OmsiMapSession Session;
            public OmsiMapSummary Summary;
            public List<OmsiChronoVariant> ChronoVariants;

            /// <summary>The paths as given, under which the map's imagery is stored.</summary>
            public string ImageryKey;
        }

        private Task<MapReading> mapOpening;
        private int mapOpeningGeneration;
        private WelcomeScreen welcomeScreen;

        /// <summary>True while a map is read to be opened.</summary>
        private bool OpeningMap => mapOpening != null;

        /// <summary>Opens the session and reads the map; touches no Unity object, so it runs on any thread.</summary>
        private static MapReading ReadMap(string globalConfigPath, string projectFilePath)
        {
            var session = string.IsNullOrEmpty(projectFilePath)
                ? OmsiMapSession.OpenReadOnly(globalConfigPath)
                : OmsiMapSession.OpenProject(globalConfigPath, projectFilePath);
            var summary = session.Read();
            session.WarmUpIdBoundarySync(summary);
            return new MapReading
            {
                Session = session,
                Summary = summary,
                ChronoVariants = ReadChronoVariants(session.Source),
                ImageryKey = globalConfigPath + "|" + projectFilePath
            };
        }

        /// <summary>
        /// Reads a map on a worker thread and shows it when it is read, then calls <paramref name="opened"/>. A map opened
        /// meanwhile replaces this one; when reading fails, <paramref name="failed"/> runs if given, else the status shows
        /// <paramref name="failure"/> and the reason.
        /// </summary>
        /// <param name="projectFilePath">The project whose workspace is used; null opens the map read-only.</param>
        private void OpenMapInBackground(string globalConfigPath, string projectName, string projectFilePath, string failure, Action opened,
            bool keepView = false, Action<Exception> failed = null, bool promptSignal = true)
        {
            // Another map replaces the one the signals window works on: asked before the map is read, so Keep editing leaves everything as it is.
            if (promptSignal && !SignalToolMayYield(SignalExitKind.ViewChange, () => OpenMapInBackground(globalConfigPath, projectName, projectFilePath, failure, opened, keepView, failed, promptSignal)))
                return;
            // A terrain or paint stroke still held is finished before the map is read, so the reading sees what it wrote.
            if (session != null && currentSummary != null && activeTool == EditorTool.Terrain)
                ReleaseTerrain();
            // Label lines typed in the open map are written before the new map is read (the same workspace may be opened again).
            FlushLabelEdits();
            var generation = ++mapOpeningGeneration;
            var started = PerformanceProfiler.Active.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var task = Task.Run(() => ReadMap(globalConfigPath, projectFilePath));
            mapOpening = task;
            welcomeScreen?.SetEnabled(false);
            // The fields of the open map lock (CanEditObjects): text typed now would be lost when the new map shows.
            RenderInspector();
            UpdateToolbar();
            var name = string.IsNullOrWhiteSpace(projectName)
                ? Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(globalConfigPath)))
                : projectName;
            SetStatusT("map.status.opening", ("name", name));
            StartCoroutine(FinishOpening(task, generation, projectName, name, started, failure, opened, keepView, failed));
        }

        /// <summary>Reads the open map again on a worker thread through the same session, keeping the view.</summary>
        private void ReloadMapInBackground(Action afterReload = null, Action<Exception> failed = null, bool discardLabelEdits = false)
        {
            if (session == null)
                return;
            if (discardLabelEdits)
                FlushLabelEdits(true);
            OpenMapInBackground(session.GlobalConfigPath, currentProjectName, session.ProjectFilePath, string.Empty, afterReload, keepView: true, failed: failed, promptSignal: false);
        }

        private IEnumerator FinishOpening(Task<MapReading> task, int generation, string projectName, string displayName, long started, string failure, Action opened, bool keepView, Action<Exception> failed)
        {
            while (!task.IsCompleted)
                yield return null;
            if (generation != mapOpeningGeneration)
                yield break; // a newer opening keeps the fields locked and draws them anew itself
            mapOpening = null;
            welcomeScreen?.SetEnabled(true);
            if (task.IsFaulted)
            {
                var exception = task.Exception?.GetBaseException();
                Debug.LogException(exception);
                // The map that stays is editable again.
                RenderInspector();
                UpdateToolbar();
                if (failed != null)
                    failed(exception);
                else
                    SetStatus(failure + exception?.Message);
                yield break;
            }
            try
            {
                ShowMap(task.Result, projectName, keepView);
                if (started != 0)
                {
                    var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    var detail = currentSummary != null
                        ? displayName + " (" + currentSummary.Tiles.Count + " tiles)"
                        : displayName;
                    PerformanceProfiler.Active.RecordEvent("OpenMap", elapsedMs, detail);
                }
                opened?.Invoke();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                RenderInspector();
                UpdateToolbar();
                if (failed != null)
                    failed(exception);
                else
                    SetStatus(failure + exception.Message);
            }
        }
    }
}
