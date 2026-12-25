using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Serialization;
using StrmAssistant.Mod;
using StrmAssistant.Common.Optical;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StrmAssistant.Common
{
    public partial class MediaInfoApi
    {
        private readonly ILogger _logger;
        private readonly ILibraryManager _libraryManager;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly IItemRepository _itemRepository;
        private readonly IJsonSerializer _jsonSerializer;
        private readonly IFileSystem _fileSystem;
        private readonly IProviderManager _providerManager;
        private readonly ILibraryMonitor _libraryMonitor;

        private const string MediaInfoFileExtension = "-mediainfo.json";

        internal class MediaSourceWithChapters
        {
            public MediaSourceInfo MediaSourceInfo { get; set; }
            public List<ChapterInfo> Chapters { get; set; } = new List<ChapterInfo>();
            public bool? ZeroFingerprintConfidence { get; set; }
            public string EmbeddedImage { get; set; }
        }

        public MediaInfoApi(ILibraryManager libraryManager, IFileSystem fileSystem, IProviderManager providerManager,
            IMediaSourceManager mediaSourceManager, IItemRepository itemRepository, IJsonSerializer jsonSerializer,
            ILibraryMonitor libraryMonitor)
        {
            _logger = Plugin.Instance.Logger;
            _libraryManager = libraryManager;
            _fileSystem = fileSystem;
            _providerManager = providerManager;
            _mediaSourceManager = mediaSourceManager;
            _itemRepository = itemRepository;
            _jsonSerializer = jsonSerializer;

            _libraryMonitor = libraryMonitor;
        }

        private void ChangeSidecar(string path, Action change)
        {
            bool notified = false;
            try
            {
                _libraryMonitor.ReportFileSystemChangeBeginning(path);
                notified = true;
            }
            catch (Exception e)
            {
                // Notification failure must not prevent the original JSON operation.
                _logger.Warn("MediaInfoPersist - Monitor begin notification failed: " + e.Message);
            }
            try
            {
                change();
            }
            catch (Exception e)
            {
                _logger.Error("MediaInfoPersist - JSON file operation failed: " + path + " - " + e.Message);
                throw;
            }
            finally
            {
                if (notified)
                {
                    try { _libraryMonitor.ReportFileSystemChangeComplete(path, false); }
                    catch (Exception e)
                    {
                        _logger.Warn("MediaInfoPersist - Monitor complete notification failed: " + e.Message);
                    }
                }
            }
        }

        public List<MediaSourceInfo> GetStaticMediaSources(BaseItem item, bool enableAlternateMediaSources)
        {
            var options = _libraryManager.GetLibraryOptions(item);
            var folders = _libraryManager.GetCollectionFolders(item);
            return _mediaSourceManager.GetStaticMediaSources(item, enableAlternateMediaSources,
                false, false, folders, options, null, null);
        }

        public MetadataRefreshOptions GetMediaInfoRefreshOptions()
        {
            return new MetadataRefreshOptions(new DirectoryService(_logger, _fileSystem))
            {
                EnableRemoteContentProbe = true,
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ReplaceAllMetadata = false,
                ImageRefreshMode = MetadataRefreshMode.ValidationOnly,
                ReplaceAllImages = false,
                EnableThumbnailImageExtraction = false,
                EnableSubtitleDownloading = false
            };
        }

        public static string GetMediaInfoJsonPath(BaseItem item)
        {
            var jsonRootFolder = Plugin.Instance.MediaInfoExtractStore.GetOptions().MediaInfoJsonRootFolder;

            var relativePath = item.ContainingFolderPath;
            if (!string.IsNullOrEmpty(jsonRootFolder) && Path.IsPathRooted(item.ContainingFolderPath))
            {
                relativePath = Path.GetRelativePath(Path.GetPathRoot(item.ContainingFolderPath)!,
                    item.ContainingFolderPath);
            }

            var mediaInfoJsonPath = !string.IsNullOrEmpty(jsonRootFolder)
                ? Path.Combine(jsonRootFolder, relativePath, item.FileNameWithoutExtension + MediaInfoFileExtension)
                : Path.Combine(item.ContainingFolderPath!, item.FileNameWithoutExtension + MediaInfoFileExtension);

            return mediaInfoJsonPath;
        }

        private async Task<bool> SerializeMediaInfo(BaseItem item, IDirectoryService directoryService, bool overwrite,
            string source)
        {
            var mediaInfoJsonPath = GetMediaInfoJsonPath(item);
            var file = directoryService.GetFile(mediaInfoJsonPath);

            if (overwrite || file?.Exists != true)
            {
                try
                {
                    var options = _libraryManager.GetLibraryOptions(item);
                    var mediaSources = item.GetMediaSources(false, false, options);
                    var chapters = _itemRepository.GetChapters(item);
                    var mediaSourcesWithChapters = mediaSources.Select(mediaSource =>
                            new MediaSourceWithChapters
                                { MediaSourceInfo = mediaSource, Chapters = chapters })
                        .ToList();

                    foreach (var jsonItem in mediaSourcesWithChapters)
                    {
                        jsonItem.MediaSourceInfo.Id = null;
                        jsonItem.MediaSourceInfo.ItemId = null;
                        jsonItem.MediaSourceInfo.Path = null;

                        foreach (var subtitle in jsonItem.MediaSourceInfo.MediaStreams.Where(m =>
                                     m.IsExternal && m.Type == MediaStreamType.Subtitle &&
                                     m.Protocol == MediaProtocol.File))
                        {
                            subtitle.Path = _fileSystem.GetFileInfo(subtitle.Path).Name;
                        }

                        foreach (var chapter in jsonItem.Chapters)
                        {
                            chapter.ImageTag = null;
                        }

                        if (item is Episode)
                        {
                            jsonItem.ZeroFingerprintConfidence =
                                !string.IsNullOrEmpty(_itemRepository.GetIntroDetectionFailureResult(item.InternalId));
                        }

                        if (item is Audio)
                        {
                            var primaryImageInfo = item.GetImageInfo(ImageType.Primary, 0);
                            if (primaryImageInfo != null && _fileSystem.FileExists(primaryImageInfo.Path))
                            {
                                var imageBytes = await _fileSystem
                                    .ReadAllBytesAsync(primaryImageInfo.Path, CancellationToken.None)
                                    .ConfigureAwait(false);
                                var base64String = Convert.ToBase64String(imageBytes);
                                jsonItem.EmbeddedImage = base64String;
                            }
                        }
                    }

                    var parentDirectory = Path.GetDirectoryName(mediaInfoJsonPath);
                    if (!string.IsNullOrEmpty(parentDirectory))
                    {
                        Directory.CreateDirectory(parentDirectory);
                    }

                    ChangeSidecar(mediaInfoJsonPath, () => _jsonSerializer.SerializeToFile(mediaSourcesWithChapters, mediaInfoJsonPath));

                    _logger.Info("MediaInfoPersist - Serialization Success (" + source + "): " + mediaInfoJsonPath);

                    return true;
                }
                catch (Exception e)
                {
                    _logger.Error("MediaInfoPersist - Serialization Failed (" + source + "): " + mediaInfoJsonPath);
                    _logger.Error(e.Message);
                    _logger.Debug(e.StackTrace);
                }
            }

            return false;
        }

        public async Task<bool> SerializeMediaInfo(long itemId, IDirectoryService directoryService, bool overwrite,
            string source)
        {
            var workItem = _libraryManager.GetItemById(itemId);

            if (!Plugin.LibraryApi.IsLibraryInScope(workItem)) return false;

            if (workItem is Video && IsKnownOpticalItem(workItem))
            {
                var active = ReadActiveOpticalEntry(workItem);
                // Do not replace a good portable media-info backup with a partial native refresh result.
                if (active != null && !HasCurrentOpticalMain(workItem, active.Catalog))
                {
                    _logger.Info("ISO MediaInfo - serialization skipped while native metadata is incomplete: item " + workItem.InternalId);
                    return false;
                }
            }
            if (!Plugin.LibraryApi.HasMediaInfo(workItem))
            {
                _logger.Info("MediaInfoPersist - Serialization Skipped - No MediaInfo (" + source + ")");
                return false;
            }
            
            var ds = directoryService ?? new DirectoryService(_logger, _fileSystem);

            return await SerializeMediaInfo(workItem, ds, overwrite, source).ConfigureAwait(false);
        }

        public async Task<bool> DeserializeMediaInfo(BaseItem item, IDirectoryService directoryService, string source,
            bool ignoreFileChange)
        {
            var workItem = _libraryManager.GetItemById(item.InternalId);

            if (Plugin.LibraryApi.HasMediaInfo(workItem)) return true;

            var mediaInfoJsonPath = GetMediaInfoJsonPath(item);
            var file = directoryService.GetFile(mediaInfoJsonPath);

            if (file?.Exists == true)
            {
                try
                {
                    var mediaSourceWithChapters =
                        (await _jsonSerializer
                            .DeserializeFromFileAsync<List<MediaSourceWithChapters>>(mediaInfoJsonPath)
                            .ConfigureAwait(false)).ToArray()[0];

                    if (mediaSourceWithChapters?.MediaSourceInfo?.RunTimeTicks.HasValue is true &&
                        (ignoreFileChange || !Plugin.LibraryApi.HasFileChanged(item, directoryService)))
                    {
                        foreach (var subtitle in mediaSourceWithChapters.MediaSourceInfo.MediaStreams.Where(m =>
                                     m.IsExternal && m.Type == MediaStreamType.Subtitle &&
                                     m.Protocol == MediaProtocol.File))
                        {
                            subtitle.Path = Path.Combine(workItem.ContainingFolderPath,
                                _fileSystem.GetFileInfo(subtitle.Path).Name);
                        }

                        _itemRepository.SaveMediaStreams(item.InternalId,
                            mediaSourceWithChapters.MediaSourceInfo.MediaStreams, CancellationToken.None);

                        if (workItem is Audio && !string.IsNullOrEmpty(mediaSourceWithChapters.EmbeddedImage))
                        {
                            var imageBytes = Convert.FromBase64String(mediaSourceWithChapters.EmbeddedImage);
                            var tempPath = Path.Combine(Plugin.Instance.ApplicationPaths.TempDirectory,
                                Guid.NewGuid() + ".jpg");
                            await _fileSystem.WriteAllBytesAsync(tempPath, imageBytes, CancellationToken.None)
                                .ConfigureAwait(false);

                            var libraryOptions = _libraryManager.GetLibraryOptions(workItem);
                            await _providerManager.SaveImage(workItem, libraryOptions, tempPath, ImageType.Primary,
                                    null, Array.Empty<long>(), directoryService, false, CancellationToken.None)
                                .ConfigureAwait(false);
                        }

                        workItem.Size = mediaSourceWithChapters.MediaSourceInfo.Size.GetValueOrDefault();
                        workItem.RunTimeTicks = mediaSourceWithChapters.MediaSourceInfo.RunTimeTicks;
                        workItem.Container = mediaSourceWithChapters.MediaSourceInfo.Container;
                        workItem.TotalBitrate = mediaSourceWithChapters.MediaSourceInfo.Bitrate.GetValueOrDefault();

                        var videoStream = mediaSourceWithChapters.MediaSourceInfo.MediaStreams
                            .Where(s => s.Type == MediaStreamType.Video && s.Width.HasValue && s.Height.HasValue)
                            .OrderByDescending(s => (long)s.Width.Value * s.Height.Value)
                            .FirstOrDefault();

                        if (videoStream != null)
                        {
                            workItem.Width = videoStream.Width.GetValueOrDefault();
                            workItem.Height = videoStream.Height.GetValueOrDefault();
                        }

                        _libraryManager.UpdateItems(new List<BaseItem> { workItem }, null,
                            ItemUpdateType.MetadataImport, false, false, null, CancellationToken.None);

                        if (workItem is Video video)
                        {
                            ChapterChangeTracker.BypassInstance(video);
                            await DeserializeChapterInfo(video, mediaSourceWithChapters.Chapters, directoryService,
                                source).ConfigureAwait(false);

                            if (video is Episode && mediaSourceWithChapters.ZeroFingerprintConfidence is true)
                            {
                                _itemRepository.LogIntroDetectionFailureFailure(video.InternalId,
                                    item.DateModified.ToUnixTimeSeconds());
                            }
                        }

                        _logger.Info("MediaInfoPersist - Deserialization Success (" + source + "): " + mediaInfoJsonPath);

                        return true;
                    }

                    _logger.Info("MediaInfoPersist - Deserialization Skipped (" + source + "): " + mediaInfoJsonPath);
                }
                catch (Exception e)
                {
                    _logger.Error("MediaInfoPersist - Deserialization Failed (" + source + "): " + mediaInfoJsonPath);
                    _logger.Error(e.Message);
                    _logger.Debug(e.StackTrace);
                }
            }

            return false;
        }

        public static string GetOpticalDiscInfoPath(BaseItem item)
        {
            var json=GetMediaInfoJsonPath(item);
            return json.Substring(0,json.Length-MediaInfoFileExtension.Length)+"-discinfo.json";
        }

        private sealed class OpticalCacheEntry
        {
            public string Identity { get; set; }
            public OpticalDiscInfo Catalog { get; set; }
            public OpticalMainSnapshot MainSnapshot { get; set; }
            public string SourceStamp { get; set; }
            public string SourceValidator { get; set; }
        }
        private static string OpticalCachePath(BaseItem item) => Path.Combine(Plugin.Instance.ApplicationPaths.DataPath,"strmassistant-optical",item.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture)+".json");
        internal static string OpticalIdentity(BaseItem item)
        {
            var local=new FileInfo(item.Path);var stamp=local.Exists?local.LastWriteTimeUtc.Ticks+":"+local.Length:"remote";
            using var sha=System.Security.Cryptography.SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(item.Path+"\n"+stamp)));
        }
        internal bool HasOpticalDiscInfo(BaseItem item) => ReadOpticalDiscInfo(item)!=null;
        private void WriteOpticalJson<T>(string path,T info,bool notify)
        {
            var folder=Path.GetDirectoryName(path);Directory.CreateDirectory(folder);
            var temp=Path.Combine(folder,".strmassistant-"+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(info,new System.Text.Json.JsonSerializerOptions{WriteIndented=true});
                if (json.Length > 16 * 1024 * 1024) throw new IOException("Optical cache size limit exceeded.");
                File.WriteAllBytes(temp,json);
                if(notify)ChangeSidecar(path,()=>File.Move(temp,path,true));else File.Move(temp,path,true);
            }
            finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        // Active server metadata is kept inside Emby's writable data folder, even if portable sidecars are disabled.
        // The optional backup follows the existing MediaInfo JSON root and never forces media-folder write permission.
        internal bool SaveOpticalDiscInfo(BaseItem item, OpticalDiscInfo info, OpticalMainSnapshot snapshot = null, string expectedStamp = null, bool writeBackup = true, string sourceValidator = null)
        {
            try
            {
                var stamp = OpticalSourceStamp(item);
                if (expectedStamp != null && !string.Equals(stamp, expectedStamp, StringComparison.Ordinal)) return false;
                var previous = ReadActiveOpticalEntry(item);
                WriteOpticalJson(OpticalCachePath(item), new OpticalCacheEntry { Identity=OpticalIdentity(item), SourceStamp=stamp, Catalog=info,
                    MainSnapshot=snapshot ?? previous?.MainSnapshot, SourceValidator=sourceValidator ?? previous?.SourceValidator }, false);
            }
            catch(Exception e){_logger.Warn("ISO MediaInfo - active catalog write failed: "+e.GetType().Name); return false;}
            if(!writeBackup || Plugin.Instance.MediaInfoExtractStore.GetOptions().PersistMediaInfoMode==Options.MediaInfoExtractOptions.PersistMediaInfoOption.None.ToString())return true;
            var path=GetOpticalDiscInfoPath(item);
            try{WriteOpticalJson(path,info,true);_logger.Info("ISO MediaInfo - catalog saved: "+path);}
            catch(Exception e){_logger.Warn("ISO MediaInfo - catalog backup write failed: "+e.GetType().Name+" - "+path);}
            return true;
        }
        private static bool ReadableOpticalJson(string path)
        {var file=new FileInfo(path);return file.Exists&&file.Length>0&&file.Length<=16*1024*1024;}
        private static OpticalDiscInfo ValidateOpticalDiscInfo(OpticalDiscInfo info)
        { return info?.SchemaVersion==1&&info.Titles!=null&&info.Titles.Count<=4096&&!string.IsNullOrWhiteSpace(info.MainTitleId)&&info.Titles.Any(t=>t!=null&&t.TitleId==info.MainTitleId&&t.ProbeStatus=="complete")?info:null; }
        internal OpticalDiscInfo ReadOpticalDiscInfo(BaseItem item)
        {
            try
            {
                var entry = ReadActiveOpticalEntry(item);
                if (entry != null) return entry.Catalog;
                // A present active entry whose identity changed must never fall through to an older backup.
                if (File.Exists(OpticalCachePath(item))) return null;
            }
            catch(Exception e) when(e is IOException||e is UnauthorizedAccessException||e is System.Text.Json.JsonException||e is ArgumentException){ }
            try
            {
                var path=GetOpticalDiscInfoPath(item); if(!ReadableOpticalJson(path))return null;
                var source=new FileInfo(item.Path);
                if(source.Exists&&source.LastWriteTimeUtc>File.GetLastWriteTimeUtc(path)&&Plugin.Instance.MediaInfoExtractStore.GetOptions().PersistMediaInfoMode!=Options.MediaInfoExtractOptions.PersistMediaInfoOption.Restore.ToString())return null;
                return ValidateOpticalDiscInfo(System.Text.Json.JsonSerializer.Deserialize<OpticalDiscInfo>(File.ReadAllText(path)));
            }
            catch(Exception e) when(e is IOException||e is UnauthorizedAccessException||e is System.Text.Json.JsonException||e is ArgumentException){return null;}
        }
        internal void RemoveOpticalCache(BaseItem item)
        {try{File.Delete(OpticalCachePath(item));}catch(Exception e) when(e is IOException||e is UnauthorizedAccessException){_logger.Warn("ISO MediaInfo - active catalog delete failed: "+e.GetType().Name);}}

        public void DeleteMediaInfoJson(BaseItem item, IDirectoryService directoryService, string source)
        {
            var mediaInfoJsonPath = GetMediaInfoJsonPath(item);

            var file = directoryService.GetFile(mediaInfoJsonPath);
            var discPath=GetOpticalDiscInfoPath(item);
            RemoveOpticalCache(item);
            if(OpticalMediaInfoApi.IsIso(item.Path,item.Container)&&File.Exists(discPath))try{ChangeSidecar(discPath,()=>_fileSystem.DeleteFile(discPath));}catch(Exception e){_logger.Warn("ISO MediaInfo - catalog delete failed: "+e.GetType().Name);}

            if (file?.Exists is true)
            {
                try
                {
                    _logger.Info($"MediaInfoPersist - Attempting to delete ({source}): {mediaInfoJsonPath}");
                    ChangeSidecar(mediaInfoJsonPath, () => _fileSystem.DeleteFile(mediaInfoJsonPath));

                    var jsonRoot = Plugin.Instance.MediaInfoExtractStore.GetOptions().MediaInfoJsonRootFolder;

                    if (!string.IsNullOrWhiteSpace(jsonRoot))
                    {
                        jsonRoot = _fileSystem.GetFullPath(jsonRoot).TrimEnd(Path.DirectorySeparatorChar);

                        var currentDir =
                            _fileSystem.GetFullPath(_fileSystem.GetDirectoryName(mediaInfoJsonPath) ?? string.Empty);

                        while (!string.IsNullOrEmpty(currentDir) &&
                               !string.Equals(currentDir, jsonRoot, StringComparison.OrdinalIgnoreCase) &&
                               CommonUtility.IsDirectoryEmpty(currentDir))
                        {
                            _logger.Info(
                                $"MediaInfoPersist - Attempting to delete empty folder ({source}): {currentDir}");
                            _fileSystem.DeleteDirectory(currentDir, false);
                            currentDir = Path.GetDirectoryName(currentDir);
                        }
                    }
                }
                catch (Exception e)
                {
                    _logger.Error(e.Message);
                    _logger.Debug(e.StackTrace);
                }
            }
        }

        public async Task<bool> DeserializeIntroMarker(Episode item, IDirectoryService directoryService, string source)
        {
            var mediaInfoJsonPath = GetMediaInfoJsonPath(item);
            var file = directoryService.GetFile(mediaInfoJsonPath);

            if (file?.Exists == true)
            {
                try
                {
                    var mediaSourceWithChapters =
                        (await _jsonSerializer
                            .DeserializeFromFileAsync<List<MediaSourceWithChapters>>(mediaInfoJsonPath)
                            .ConfigureAwait(false)).ToArray()[0];

                    if (mediaSourceWithChapters.ZeroFingerprintConfidence is true)
                    {
                        _itemRepository.LogIntroDetectionFailureFailure(item.InternalId,
                            item.DateModified.ToUnixTimeSeconds());

                        _logger.Info("ChapterInfoPersist - Log Zero Fingerprint Confidence (" + source + "): " + mediaInfoJsonPath);

                        return true;
                    }

                    var introStart = mediaSourceWithChapters.Chapters
                        .FirstOrDefault(c => c.MarkerType == MarkerType.IntroStart);

                    var introEnd = mediaSourceWithChapters.Chapters
                        .FirstOrDefault(c => c.MarkerType == MarkerType.IntroEnd);

                    if (introStart != null && introEnd != null && introEnd.StartPositionTicks > introStart.StartPositionTicks)
                    {
                        var chapters = _itemRepository.GetChapters(item);
                        chapters.RemoveAll(c =>
                            c.MarkerType == MarkerType.IntroStart || c.MarkerType == MarkerType.IntroEnd);
                        chapters.Add(introStart);
                        chapters.Add(introEnd);
                        chapters.Sort((c1, c2) => c1.StartPositionTicks.CompareTo(c2.StartPositionTicks));

                        ChapterChangeTracker.BypassInstance(item);
                        _itemRepository.SaveChapters(item.InternalId, chapters);

                        _logger.Info("ChapterInfoPersist - Deserialization Success (" + source + "): " + mediaInfoJsonPath);

                        return true;
                    }
                }
                catch (Exception e)
                {
                    _logger.Error("ChapterInfoPersist - Deserialization Failed (" + source + "): " + mediaInfoJsonPath);
                    _logger.Error(e.Message);
                    _logger.Debug(e.StackTrace);
                }
            }

            return false;
        }

        public async Task<bool> DeserializeChapterInfo(Video item, List<ChapterInfo> chapters,
            IDirectoryService directoryService, string source)
        {
            var thumbnailResult = false;

            if (Plugin.Instance.IsModSupported || !item.IsShortcut)
            {
                var localThumbnailSets =
                    Video.GetLocalThumbnailSetInfos(item.Path, item.Id, false, directoryService);

                if (localThumbnailSets.Length > 0)
                {
                    var options = _libraryManager.GetLibraryOptions(item);
                    var dummyLibraryOptions = new LibraryOptions
                    {
                        ThumbnailImagesIntervalSeconds = 10,
                        CacheImages = options.CacheImages
                    };

                    thumbnailResult = await Plugin.VideoThumbnailApi.RefreshThumbnailImages(item,
                        dummyLibraryOptions, directoryService, chapters, false, false,
                        CancellationToken.None);

                    if (thumbnailResult)
                    {
                        _logger.Info("ChapterInfoPersist - Video Thumbnail Restore Success (" + source + "): " +
                                     localThumbnailSets[0].Path);
                    }
                }
            }

            _itemRepository.SaveChapters(item.InternalId, true, chapters);

            return thumbnailResult;
        }

        public void QueueRefreshAlternateVersions(BaseItem item, MetadataRefreshOptions options, bool force)
        {
            if (!(item is Video video)) return;

            var altIds = video.GetAlternateVersionIds();

            if (!altIds.Any()) return;

            var itemsToRefresh = force
                ? altIds
                : _libraryManager.GetItemList(new InternalItemsQuery
                    {
                        ItemIds = altIds.ToArray(),
                        HasPath = true,
                        HasAudioStream = false,
                        MediaTypes = new[] { MediaType.Video }
                    })
                    .Select(i => i.InternalId);

            foreach (var altId in itemsToRefresh)
            {
                _providerManager.QueueRefresh(altId, options, RefreshPriority.Normal);
            }
        }

        public BaseItem GetItemByMediaSourceId(BaseItem item, string mediaSourceId)
        {
            if (string.IsNullOrEmpty(mediaSourceId)) return null;

            BaseItem targetItem = null;

            if (item.GetDefaultMediaSourceId() == mediaSourceId)
            {
                targetItem = item;
            }
            else
            {
                var mediaSource = item.GetMediaSources(true, false, null).FirstOrDefault(s => s.Id == mediaSourceId);

                if (mediaSource != null)
                {
                    targetItem = _libraryManager.GetItemById(mediaSource.ItemId);
                }
            }

            return targetItem;
        }
    }
}
