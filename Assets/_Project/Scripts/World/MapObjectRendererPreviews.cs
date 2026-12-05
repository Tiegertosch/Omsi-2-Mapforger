using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OmsiMapEditor.Core;
using OmsiMapEditor.OMSI;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace OmsiMapEditor.World
{
    /// <summary>
    /// Preview images of scenery objects for the object menu (ADR 030): each object's model, read like a kind about to be
    /// placed, drawn isometrically from the front left and above into a texture with a transparent background, a few per
    /// frame. The images
    /// are kept as PNG files below the user's data folder, named after the object and its file's time, so they are drawn
    /// once. A model the map does not use is read for its image alone and released as soon as the image is drawn, and
    /// only the latest images stay in memory, so paging through a large installation does not fill it.
    /// </summary>
    public sealed partial class MapObjectRenderer
    {
        public const int PreviewWidth = 128;
        public const int PreviewHeight = 96;

        private const int PreviewsPerFrame = 2;
        private const int PreviewKindsPerRead = 4;
        private const int PreviewTextureSize = 256;
        private const int PreviewTargetPoolSize = 4;
        private const float PreviewElevation = 30f;
        private const float PreviewAzimuth = 225f;

        /// <summary>This many images stay in memory besides those in use; older ones are read from their files again.</summary>
        private const int PreviewImagesKept = 400;

        /// <summary>Models read for their previews alone; they never join the kinds of the map.</summary>
        private sealed class PreviewBatch
        {
            public readonly HashSet<string> Waiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, KindData> Kinds = new Dictionary<string, KindData>(StringComparer.OrdinalIgnoreCase);
            public Task<LoadData> Reading;
            public LoadData Data;
            public int Generation;
        }

        private sealed class PreviewCacheRequest
        {
            public string AssetPath;
            public string InstallationRoot;
            public string CacheDirectory;
            public int ReleaseGeneration;
        }

        private sealed class PreviewCacheResult
        {
            public string AssetPath;
            public string InstallationRoot;
            public int ReleaseGeneration;
            public bool Hit;
            public int Width;
            public int Height;
            public byte[] Pixels;
        }

        private sealed class PreviewWriteRequest
        {
            public string AssetPath;
            public string InstallationRoot;
            public string CacheDirectory;
            public int Width;
            public int Height;
            public byte[] Pixels;
            public bool FlipVertically;
        }

        private sealed class PreviewWorkerChannel<T>
        {
            public readonly ConcurrentQueue<T> Queue = new ConcurrentQueue<T>();
            public readonly SemaphoreSlim Signal = new SemaphoreSlim(0);
            public readonly CancellationTokenSource Cancel = new CancellationTokenSource();
            public int PendingCount;
        }

        private enum PreviewDrawOutcome
        {
            NoModel,
            PoolBusy,
            StartedAsync,
            CompletedSync
        }

        private readonly List<string> previewQueue = new List<string>();
        private readonly HashSet<string> previewWanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> previewImages = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> previewAge = new Queue<string>();
        private readonly ConcurrentQueue<PreviewCacheResult> cacheCheckResults = new ConcurrentQueue<PreviewCacheResult>();
        private readonly List<RenderTexture> previewResolvePool = new List<RenderTexture>(PreviewTargetPoolSize);
        private readonly Queue<RenderTexture> freePreviewTargets = new Queue<RenderTexture>(PreviewTargetPoolSize);
        private PreviewWorkerChannel<PreviewCacheRequest> cacheCheckChannel;
        private PreviewWorkerChannel<PreviewWriteRequest> previewWriteChannel;
        private string previewCacheDirectory;
        private int previewReleaseGeneration;
        private int inFlightReadbacks;
        private PreviewBatch previewBatch;
        private RenderTexture previewMsaaTarget;

        // While a model is built for its preview alone: where its textures come from and which of them and Unity objects were created for it.
        private LoadData transientData;
        private readonly List<string> transientTextures = new List<string>();
        private readonly List<UnityEngine.Object> transientOwned = new List<UnityEngine.Object>();

        // Requests of one frame go to the front of the queue in their order, so the tiles shown last are drawn first.
        private int previewRequestFrame = -1;
        private int previewInsertAt;
        private CommandBuffer previewCommands;

        /// <summary>True while asked-for previews are still to be checked on disk, drawn, or read back from the GPU.</summary>
        public bool PreviewsPending =>
            previewQueue.Count > 0 ||
            (cacheCheckChannel != null && Volatile.Read(ref cacheCheckChannel.PendingCount) > 0) ||
            !cacheCheckResults.IsEmpty ||
            inFlightReadbacks > 0;

        /// <summary>A preview is ready; the texture is null when the object has no model to draw.</summary>
        public event Action<string, Texture2D> PreviewReady;

        /// <summary>Tells whether the preview of an object is shown somewhere; such an image is never dropped from memory.</summary>
        public Func<string, bool> PreviewInUse { get; set; }

        /// <summary>
        /// Asks for the preview of an object; it arrives through <see cref="PreviewReady"/>, at once when kept in memory.
        /// Disk cache lookup and PNG decoding run off the main thread; the latest requests are drawn first.
        /// </summary>
        public void RequestPreview(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return;
            if (previewImages.TryGetValue(assetPath, out var known))
            {
                PreviewReady?.Invoke(assetPath, known);
                return;
            }
            if (Time.frameCount != previewRequestFrame)
            {
                previewRequestFrame = Time.frameCount;
                previewInsertAt = 0;
            }
            if (!previewWanted.Add(assetPath))
            {
                // Asked again while waiting: to the front with the others of this frame.
                var waiting = previewQueue.IndexOf(assetPath);
                if (waiting >= previewInsertAt)
                {
                    previewQueue.RemoveAt(waiting);
                    previewQueue.Insert(previewInsertAt++, assetPath);
                }
                return;
            }
            if (installationRoot == null)
            {
                previewQueue.Insert(Math.Min(previewInsertAt++, previewQueue.Count), assetPath);
                return;
            }
            EnsurePreviewWorkers();
            Interlocked.Increment(ref cacheCheckChannel.PendingCount);
            cacheCheckChannel.Queue.Enqueue(new PreviewCacheRequest
            {
                AssetPath = assetPath,
                InstallationRoot = installationRoot,
                CacheDirectory = previewCacheDirectory,
                ReleaseGeneration = previewReleaseGeneration
            });
            cacheCheckChannel.Signal.Release();
        }

        private void EnsurePreviewWorkers()
        {
            if (string.IsNullOrEmpty(previewCacheDirectory))
                previewCacheDirectory = Path.Combine(Application.persistentDataPath, "ObjectPreviews");

            if (cacheCheckChannel == null)
            {
                var channel = new PreviewWorkerChannel<PreviewCacheRequest>();
                cacheCheckChannel = channel;
                var results = cacheCheckResults;
                Task.Run(() => RunCacheCheckWorker(channel, results));
            }
            if (previewWriteChannel == null)
            {
                var channel = new PreviewWorkerChannel<PreviewWriteRequest>();
                previewWriteChannel = channel;
                Task.Run(() => RunPreviewWriteWorker(channel));
            }
        }

        private static void RunCacheCheckWorker(PreviewWorkerChannel<PreviewCacheRequest> channel,
            ConcurrentQueue<PreviewCacheResult> results)
        {
            var token = channel.Cancel.Token;
            var maxEdge = Math.Max(PreviewWidth, PreviewHeight);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    channel.Signal.Wait(token);
                    if (!channel.Queue.TryDequeue(out var request))
                        continue;

                    var result = new PreviewCacheResult
                    {
                        AssetPath = request.AssetPath,
                        InstallationRoot = request.InstallationRoot,
                        ReleaseGeneration = request.ReleaseGeneration
                    };

                    try
                    {
                        var file = PreviewFile(request.InstallationRoot, request.CacheDirectory, request.AssetPath);
                        if (file != null && File.Exists(file))
                        {
                            var bytes = File.ReadAllBytes(file);
                            var decoded = ObjectTexturePreparation.TryDecode(bytes, maxEdge, flipVertically: true);
                            if (decoded != null && decoded.Comp == StbImageSharp.ColorComponents.RedGreenBlueAlpha)
                            {
                                result.Hit = true;
                                result.Width = decoded.Width;
                                result.Height = decoded.Height;
                                result.Pixels = decoded.Data;
                            }
                        }
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                    {
                        Debug.LogWarning("Could not read the kept preview of " + request.AssetPath + ": " + exception.Message);
                    }
                    finally
                    {
                        if (!token.IsCancellationRequested)
                            results.Enqueue(result);
                        Interlocked.Decrement(ref channel.PendingCount);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                channel.Signal.Dispose();
                channel.Cancel.Dispose();
            }
        }

        private static void RunPreviewWriteWorker(PreviewWorkerChannel<PreviewWriteRequest> channel)
        {
            var token = channel.Cancel.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    channel.Signal.Wait(token);
                    if (!channel.Queue.TryDequeue(out var request))
                        continue;

                    try
                    {
                        var file = PreviewFile(request.InstallationRoot, request.CacheDirectory, request.AssetPath);
                        if (file == null)
                            continue;
                        var topDown = request.FlipVertically
                            ? FlipRowsVerticallyCopy(request.Pixels, request.Width, request.Height, 4)
                            : request.Pixels;
                        var png = OmsiPng.EncodeRgba32(request.Width, request.Height, topDown);
                        WriteFileAtomically(file, png);
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
                                                      exception is ArgumentException)
                    {
                        Debug.LogWarning("Could not keep the preview of " + request.AssetPath + ": " + exception.Message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                channel.Signal.Dispose();
                channel.Cancel.Dispose();
            }
        }

        private static void WriteFileAtomically(string path, byte[] bytes)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path))
                    File.Delete(path);
                File.Move(temp, path);
            }
            catch
            {
                if (File.Exists(temp))
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
                throw;
            }
        }

        /// <summary>
        /// Drains decoded disk-cache hits within the frame upload budget and draws queued previews, a few per frame:
        /// of kinds the map uses from their models, of others from models read in the background while nothing else loads,
        /// a batch at a time.
        /// </summary>
        private void UpdatePreviews()
        {
            DrainCacheCheckResults();

            if (previewQueue.Count == 0 || installationRoot == null || template == null)
                return;
            var batch = previewBatch;
            if (batch != null && batch.Generation != generation)
                previewBatch = batch = null;
            if (batch != null && batch.Data == null && batch.Reading.IsCompleted)
            {
                if (batch.Reading.IsFaulted)
                {
                    // Its objects get the tile without an image, like objects without a model.
                    Debug.LogException(batch.Reading.Exception);
                    batch.Data = new LoadData();
                }
                else
                    batch.Data = batch.Reading.Result;
                foreach (var read in batch.Data.Kinds)
                    batch.Kinds[read.AssetPath] = read;
                if (batch.Data.Problems.Count > 0)
                    Debug.LogWarning("Object previews: " + batch.Data.Problems.Count + " problem(s)\n" + string.Join("\n", batch.Data.Problems));
            }

            if (PreviewInUse != null)
            {
                for (var index = previewQueue.Count - 1; index >= 0; index--)
                {
                    var queued = previewQueue[index];
                    if (PreviewInUse(queued) || (batch != null && batch.Waiting.Contains(queued)))
                        continue;
                    previewQueue.RemoveAt(index);
                    previewWanted.Remove(queued);
                }
            }

            var idle = loading == null && pending == null && stream == null;
            var drawn = 0;
            List<string> missing = null;
            for (var index = 0; index < previewQueue.Count && drawn < PreviewsPerFrame; index++)
            {
                var path = previewQueue[index];
                if (kinds.TryGetValue(path, out var kind))
                {
                    var outcome = Preview(kind, null, out var image);
                    if (outcome == PreviewDrawOutcome.PoolBusy)
                        break;
                    if (outcome == PreviewDrawOutcome.StartedAsync)
                    {
                        previewQueue.RemoveAt(index--);
                        previewBatch?.Waiting.Remove(path);
                    }
                    else
                        Finish(index--, path, image);
                    drawn++;
                }
                else if (batch != null && batch.Waiting.Contains(path))
                {
                    if (batch.Data == null)
                        continue;
                    if (batch.Kinds.TryGetValue(path, out kind))
                    {
                        var outcome = Preview(kind, batch.Data, out var image);
                        if (outcome == PreviewDrawOutcome.PoolBusy)
                            break;
                        batch.Kinds.Remove(path);
                        if (outcome == PreviewDrawOutcome.StartedAsync)
                        {
                            previewQueue.RemoveAt(index--);
                            previewBatch?.Waiting.Remove(path);
                        }
                        else
                            Finish(index--, path, image);
                    }
                    else
                        Finish(index--, path, null);
                    drawn++;
                }
                else if (requestedKinds.Contains(path))
                {
                    // Read once for the map without a model: nothing to draw.
                    if (idle)
                        Finish(index--, path, null);
                }
                else if (idle && batch == null)
                {
                    missing = missing ?? new List<string>();
                    if (missing.Count < PreviewKindsPerRead)
                        missing.Add(path);
                }
            }
            if (batch != null && batch.Data != null && batch.Waiting.Count == 0)
            {
                batch.Data.Textures.Clear();
                previewBatch = null;
            }
            if (missing == null)
                return;

            var root = installationRoot;
            var next = new PreviewBatch { Generation = generation };
            next.Waiting.UnionWith(missing);
            next.Reading = Task.Run(() =>
            {
                var data = new LoadData();
                ReadKinds(missing, root, data, PreviewTextureSize);
                return data;
            });
            previewBatch = next;
        }

        private void DrainCacheCheckResults()
        {
            // Scope accumulators are main-thread only; measure cache result application, not worker I/O or decoding.
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.PreviewCacheRead))
            {
                if (cacheCheckResults.IsEmpty)
                    return;

                var deadline = System.Diagnostics.Stopwatch.GetTimestamp() +
                    (long)(UploadBudgetMilliseconds * System.Diagnostics.Stopwatch.Frequency / 1000.0);
                while (System.Diagnostics.Stopwatch.GetTimestamp() < deadline && cacheCheckResults.TryDequeue(out var result))
                {
                    if (result.ReleaseGeneration != previewReleaseGeneration)
                        continue;
                    if (!string.Equals(result.InstallationRoot, installationRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!previewImages.ContainsKey(result.AssetPath))
                            previewWanted.Remove(result.AssetPath);
                        continue;
                    }
                    if (!previewWanted.Contains(result.AssetPath) || previewImages.ContainsKey(result.AssetPath))
                        continue;

                    if (result.Hit && result.Pixels != null && result.Width > 0 && result.Height > 0)
                    {
                        var image = new Texture2D(result.Width, result.Height, TextureFormat.RGBA32, false)
                        {
                            name = result.AssetPath,
                            wrapMode = TextureWrapMode.Clamp
                        };
                        image.SetPixelData(result.Pixels, 0);
                        image.Apply(false, true);
                        Remember(result.AssetPath, image);
                        PreviewReady?.Invoke(result.AssetPath, image);
                    }
                    else
                    {
                        if (PreviewInUse != null && !PreviewInUse(result.AssetPath))
                        {
                            previewWanted.Remove(result.AssetPath);
                            continue;
                        }
                        previewQueue.Insert(0, result.AssetPath);
                    }
                }
            }
        }

        /// <summary>
        /// Draws the preview of a kind and schedules it to be kept on disk. With <paramref name="transient"/> the kind was
        /// read for this image alone: its mesh, materials and textures are made from that data and released again, so only
        /// the image stays.
        /// </summary>
        private PreviewDrawOutcome Preview(KindData kind, LoadData transient, out Texture2D image)
        {
            image = null;
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                EnsurePreviewTargets();
                if (freePreviewTargets.Count == 0)
                    return PreviewDrawOutcome.PoolBusy;
            }

            try
            {
                if (transient != null)
                {
                    transientData = transient;
                    transientTextures.Clear();
                    transientOwned.Clear();
                    BuildKind(kind);
                }
                return DrawPreview(kind, out image);
            }
            catch (Exception exception)
            {
                // Whatever a broken model or a full disk throws: the tile shows what there is, and the queue moves on.
                Debug.LogWarning("Could not draw or keep the preview of " + kind.AssetPath + ": " + exception.Message);
                return PreviewDrawOutcome.NoModel;
            }
            finally
            {
                transientData = null;
                if (transient != null)
                {
                    for (var index = transientOwned.Count - 1; index >= 0; index--)
                        Destroy(transientOwned[index]);
                    transientOwned.Clear();
                    foreach (var path in transientTextures)
                        textures.Remove(path);
                    transientTextures.Clear();
                    kind.Mesh = null;
                    kind.Materials = null;
                    kind.BlendedMaterials = null;
                    kind.CrossMaterial = null;
                    kind.CrossMaterials = null;
                }
            }
        }

        private void Finish(int index, string path, Texture2D image)
        {
            previewQueue.RemoveAt(index);
            previewBatch?.Waiting.Remove(path);
            Remember(path, image);
            PreviewReady?.Invoke(path, image);
        }

        /// <summary>Keeps an image in memory and drops the oldest ones beyond the limit that no tile shows.</summary>
        private void Remember(string path, Texture2D image)
        {
            if (previewImages.TryGetValue(path, out var previous) && previous != null && !ReferenceEquals(previous, image))
                Destroy(previous);
            previewImages[path] = image;
            if (image == null)
                return;
            previewAge.Enqueue(path);
            for (var checks = previewAge.Count; checks > 0 && previewAge.Count > PreviewImagesKept; checks--)
            {
                var oldest = previewAge.Dequeue();
                if (PreviewInUse != null && PreviewInUse(oldest))
                {
                    previewAge.Enqueue(oldest);
                    continue;
                }
                if (!previewImages.TryGetValue(oldest, out var dropped))
                    continue;
                previewImages.Remove(oldest);
                previewWanted.Remove(oldest);
                if (dropped != null)
                    Destroy(dropped);
            }
        }

        private void EnsurePreviewTargets()
        {
            if (previewMsaaTarget == null)
            {
                previewMsaaTarget = new RenderTexture(PreviewWidth, PreviewHeight, 24, RenderTextureFormat.ARGB32)
                {
                    antiAliasing = 4,
                    name = "Object previews MSAA"
                };
                previewMsaaTarget.Create();
                previewCommands = new CommandBuffer { name = "Object preview" };
            }
            if (SystemInfo.supportsAsyncGPUReadback && previewResolvePool.Count == 0)
            {
                for (var index = 0; index < PreviewTargetPoolSize; index++)
                {
                    var resolve = new RenderTexture(PreviewWidth, PreviewHeight, 0, RenderTextureFormat.ARGB32)
                    {
                        antiAliasing = 1,
                        name = "Object preview resolve " + index
                    };
                    resolve.Create();
                    previewResolvePool.Add(resolve);
                    freePreviewTargets.Enqueue(resolve);
                }
            }
        }

        /// <summary>
        /// Draws a kind isometrically from the front left and above, framed by its bounds: trees as their crossed planes, other models with
        /// their opaque and then their see-through materials, on a transparent background.
        /// </summary>
        private PreviewDrawOutcome DrawPreview(KindData kind, out Texture2D image)
        {
            image = null;
            var model = kind.Model;
            Mesh mesh;
            Material[] materials;
            Material[] blended = null;
            Matrix4x4 matrix;
            Bounds bounds;
            if (model.IsTree)
            {
                var crossed = kind.CrossMaterial != null;
                mesh = crossed ? treeCross : kind.Mesh;
                materials = crossed ? new[] { kind.CrossMaterial } : kind.Materials;
                matrix = crossed ? CrossMatrix(model, Matrix4x4.identity) : InstanceMatrix(model, Matrix4x4.identity);
                bounds = LocalBounds(kind);
            }
            else
            {
                mesh = kind.Mesh;
                materials = kind.Materials;
                blended = kind.BlendedMaterials;
                matrix = Matrix4x4.identity;
                bounds = mesh != null ? mesh.bounds : default;
            }
            if (mesh == null || materials == null)
                return PreviewDrawOutcome.NoModel;

            EnsurePreviewTargets();
            EnsurePreviewWorkers();

            // Isometric from the front left (the model looks along +z) and 30° above: an orthographic view down onto the
            // object, framed by its bounding sphere. A positive angle about x tilts the view down.
            var centre = bounds.center;
            var radius = Mathf.Max(0.25f, bounds.extents.magnitude);
            var rotation = Quaternion.Euler(PreviewElevation, PreviewAzimuth, 0f);
            var direction = rotation * Vector3.forward;
            var distance = radius * 3f;
            var position = centre - direction * distance;
            var view = Matrix4x4.TRS(position, rotation, new Vector3(1f, 1f, -1f)).inverse;
            var aspect = (float)PreviewWidth / PreviewHeight;
            var halfHeight = FramedHalfHeight(bounds, rotation, aspect);
            var projection = Matrix4x4.Ortho(-halfHeight * aspect, halfHeight * aspect, -halfHeight, halfHeight, distance - radius * 1.5f, distance + radius * 1.5f);

            var commands = previewCommands;
            commands.Clear();
            commands.SetRenderTarget(previewMsaaTarget);
            commands.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
            commands.SetViewProjectionMatrices(view, projection);
            var instance = new[] { matrix };
            foreach (var set in new[] { materials, blended })
            {
                if (set == null)
                    continue;
                for (var submesh = 0; submesh < set.Length && submesh < mesh.subMeshCount; submesh++)
                    if (set[submesh] != null)
                        commands.DrawMeshInstanced(mesh, submesh, set[submesh], 0, instance);
            }

            if (SystemInfo.supportsAsyncGPUReadback)
            {
                var resolveTarget = freePreviewTargets.Dequeue();
                var queuedReadback = false;
                var incremented = false;
                try
                {
                    commands.Blit(previewMsaaTarget, resolveTarget);
                    Graphics.ExecuteCommandBuffer(commands);

                    var assetPath = kind.AssetPath;
                    var root = installationRoot;
                    var cacheDirectory = previewCacheDirectory;
                    var releaseGen = previewReleaseGeneration;
                    inFlightReadbacks++;
                    incremented = true;
                    AsyncGPUReadback.Request(resolveTarget, 0, TextureFormat.RGBA32, request =>
                        CompleteAsyncPreviewReadback(request, resolveTarget, assetPath, root, cacheDirectory, releaseGen));
                    queuedReadback = true;
                    return PreviewDrawOutcome.StartedAsync;
                }
                finally
                {
                    if (!queuedReadback)
                    {
                        if (incremented)
                            inFlightReadbacks = Math.Max(0, inFlightReadbacks - 1);
                        freePreviewTargets.Enqueue(resolveTarget);
                    }
                }
            }

            Graphics.ExecuteCommandBuffer(commands);

            var previous = RenderTexture.active;
            RenderTexture.active = previewMsaaTarget;
            image = new Texture2D(PreviewWidth, PreviewHeight, TextureFormat.RGBA32, false) { name = kind.AssetPath, wrapMode = TextureWrapMode.Clamp };
            image.ReadPixels(new Rect(0, 0, PreviewWidth, PreviewHeight), 0, 0, false);
            var rawBottomUp = image.GetRawTextureData<byte>().ToArray();
            image.Apply(false, true);
            RenderTexture.active = previous;

            EnqueuePreviewWrite(kind.AssetPath, installationRoot, previewCacheDirectory, PreviewWidth, PreviewHeight, rawBottomUp, flipVertically: true);
            return PreviewDrawOutcome.CompletedSync;
        }

        private void CompleteAsyncPreviewReadback(AsyncGPUReadbackRequest request, RenderTexture target, string assetPath,
            string root, string cacheDirectory, int releaseGeneration)
        {
            if (releaseGeneration != previewReleaseGeneration)
                return;
            inFlightReadbacks = Math.Max(0, inFlightReadbacks - 1);
            freePreviewTargets.Enqueue(target);

            if (request.hasError)
            {
                Debug.LogWarning("Could not read back the preview of " + assetPath + " from the GPU.");
                Remember(assetPath, null);
                PreviewReady?.Invoke(assetPath, null);
                return;
            }

            var native = request.GetData<byte>();
            var expectedBytes = PreviewWidth * PreviewHeight * 4;
            if (!native.IsCreated || native.Length < expectedBytes)
            {
                Remember(assetPath, null);
                PreviewReady?.Invoke(assetPath, null);
                return;
            }

            var raw = new byte[expectedBytes];
            NativeArray<byte>.Copy(native, 0, raw, 0, expectedBytes);

            byte[] displayPixels;
            bool flipForPng;
            if (SystemInfo.graphicsUVStartsAtTop)
            {
                // GPU readback is top-down (matching PNG); flip to bottom-up for Unity Texture2D.
                displayPixels = FlipRowsVerticallyCopy(raw, PreviewWidth, PreviewHeight, 4);
                flipForPng = false;
            }
            else
            {
                // GPU readback is bottom-up (matching Unity Texture2D); flip on the background writer for PNG.
                displayPixels = raw;
                flipForPng = true;
            }

            var image = new Texture2D(PreviewWidth, PreviewHeight, TextureFormat.RGBA32, false)
            {
                name = assetPath,
                wrapMode = TextureWrapMode.Clamp
            };
            image.SetPixelData(displayPixels, 0);
            image.Apply(false, true);
            Remember(assetPath, image);
            PreviewReady?.Invoke(assetPath, image);

            EnqueuePreviewWrite(assetPath, root, cacheDirectory, PreviewWidth, PreviewHeight, raw, flipForPng);
        }

        private void EnqueuePreviewWrite(string assetPath, string root, string cacheDirectory, int width, int height,
            byte[] pixels, bool flipVertically)
        {
            if (previewWriteChannel == null || root == null || string.IsNullOrEmpty(cacheDirectory) || pixels == null)
                return;
            previewWriteChannel.Queue.Enqueue(new PreviewWriteRequest
            {
                AssetPath = assetPath,
                InstallationRoot = root,
                CacheDirectory = cacheDirectory,
                Width = width,
                Height = height,
                Pixels = pixels,
                FlipVertically = flipVertically
            });
            previewWriteChannel.Signal.Release();
        }

        private static byte[] FlipRowsVerticallyCopy(byte[] source, int width, int height, int channels)
        {
            var stride = width * channels;
            var flipped = new byte[source.Length];
            for (var row = 0; row < height; row++)
                Buffer.BlockCopy(source, row * stride, flipped, (height - 1 - row) * stride, stride);
            return flipped;
        }

        /// <summary>
        /// Half the height of an orthographic view that holds the corners of the bounds seen along the rotation, with a small
        /// margin, so flat objects fill the image as well as tall ones.
        /// </summary>
        private static float FramedHalfHeight(Bounds bounds, Quaternion rotation, float aspect)
        {
            var inverse = Quaternion.Inverse(rotation);
            float halfWidth = 0f, halfHeight = 0f;
            for (var corner = 0; corner < 8; corner++)
            {
                var offset = new Vector3((corner & 1) == 0 ? -bounds.extents.x : bounds.extents.x, (corner & 2) == 0 ? -bounds.extents.y : bounds.extents.y,
                    (corner & 4) == 0 ? -bounds.extents.z : bounds.extents.z);
                var seen = inverse * offset;
                halfWidth = Mathf.Max(halfWidth, Mathf.Abs(seen.x));
                halfHeight = Mathf.Max(halfHeight, Mathf.Abs(seen.y));
            }
            return Mathf.Max(0.1f, Mathf.Max(halfHeight, halfWidth / aspect) * 1.06f);
        }

        /// <summary>Where the preview of an object is kept: named after the installation, the object and the time of its file.</summary>
        private static string PreviewFile(string root, string cacheDirectory, string assetPath)
        {
            if (root == null || string.IsNullOrEmpty(cacheDirectory) || string.IsNullOrWhiteSpace(assetPath))
                return null;
            try
            {
                var scoPath = OmsiRelativePath.Resolve(root, assetPath);
                var stamp = File.Exists(scoPath) ? File.GetLastWriteTimeUtc(scoPath).Ticks : 0L;
                using (var md5 = MD5.Create())
                {
                    var key = Encoding.UTF8.GetBytes((root + "|" + assetPath).ToLowerInvariant() + "|" + stamp + "|2");
                    var name = BitConverter.ToString(md5.ComputeHash(key)).Replace("-", string.Empty).ToLowerInvariant();
                    return Path.Combine(cacheDirectory, name + ".png");
                }
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private void ReleasePreviews()
        {
            previewReleaseGeneration++;
            var oldCacheCheck = cacheCheckChannel;
            cacheCheckChannel = null;
            oldCacheCheck?.Cancel.Cancel();

            var oldWrite = previewWriteChannel;
            previewWriteChannel = null;
            oldWrite?.Cancel.Cancel();

            while (cacheCheckResults.TryDequeue(out _))
            {
            }
            inFlightReadbacks = 0;

            foreach (var image in previewImages.Values)
                if (image != null)
                    Destroy(image);
            previewImages.Clear();
            previewAge.Clear();
            previewBatch = null;
            previewQueue.Clear();
            previewWanted.Clear();
            for (var index = transientOwned.Count - 1; index >= 0; index--)
                Destroy(transientOwned[index]);
            transientOwned.Clear();
            transientTextures.Clear();
            freePreviewTargets.Clear();
            foreach (var target in previewResolvePool)
            {
                if (target != null)
                {
                    target.Release();
                    Destroy(target);
                }
            }
            previewResolvePool.Clear();
            if (previewMsaaTarget != null)
            {
                previewMsaaTarget.Release();
                Destroy(previewMsaaTarget);
                previewMsaaTarget = null;
            }
            previewCommands?.Release();
            previewCommands = null;
        }
    }
}
