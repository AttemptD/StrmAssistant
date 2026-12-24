using System;
using System.IO;
using System.Linq;
using Mono.Cecil;

if (args.Length != 2) throw new ArgumentException("Usage: HostContracts <Emby server managed assembly directory> <plugin DLL>");
var host = Path.GetFullPath(args[0]);
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(host);
var parameters = new ReaderParameters { AssemblyResolver = resolver };
using var plugin = AssemblyDefinition.ReadAssembly(Path.GetFullPath(args[1]), parameters);
int checkedMembers = 0;
foreach (var member in plugin.MainModule.GetMemberReferences())
{
    var scope = member.DeclaringType.Scope?.Name ?? "";
    if (!scope.StartsWith("MediaBrowser.", StringComparison.Ordinal) && !scope.StartsWith("Emby.", StringComparison.Ordinal))
        continue;
    if (!File.Exists(Path.Combine(host, scope + ".dll")))
        throw new FileNotFoundException("Missing real server assembly: " + scope);
    if (member is MethodReference mr && mr.Resolve() is null ||
        member is FieldReference fr && fr.Resolve() is null)
        throw new MissingMemberException(member.FullName);
    checkedMembers++;
}
Console.WriteLine($"PASS: {checkedMembers} linked host member references resolve");

using var providers = AssemblyDefinition.ReadAssembly(Path.Combine(host, "Emby.Providers.dll"), parameters);
Console.WriteLine("Provider version: " + providers.Name.Version);
void Check(string typeName, string name, string returnType, params string[] types)
{
    var t = providers.MainModule.GetType(typeName) ?? throw new TypeLoadException(typeName);
    while (t != null)
    {
        var found = t.Methods.Any(m => m.IsPublic && !m.IsStatic && m.Name == name &&
            m.ReturnType.FullName == returnType &&
            m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(types));
        if (found)
        {
            Console.WriteLine("PASS: " + typeName + "." + name);
            return;
        }
        t = t.BaseType?.Resolve();
    }
    throw new MissingMethodException(typeName, name);
}
const string item = "MediaBrowser.Controller.Entities.BaseItem";
const string directory = "MediaBrowser.Controller.Providers.IDirectoryService";
const string library = "MediaBrowser.Model.Configuration.LibraryOptions";
const string token = "System.Threading.CancellationToken";
const string season = "MediaBrowser.Controller.Entities.TV.Season";
const string episode = "MediaBrowser.Controller.Entities.TV.Episode";
Check("Emby.Providers.MediaInfo.SubtitleResolver", ".ctor", "System.Void",
    "MediaBrowser.Model.Globalization.ILocalizationManager","MediaBrowser.Model.IO.IFileSystem","MediaBrowser.Controller.Library.ILibraryManager");
Check("Emby.Providers.MediaInfo.SubtitleResolver", "GetExternalTracks",
    "System.Collections.Generic.List`1<MediaBrowser.Model.Entities.MediaStream>",
    item,"System.Int32",directory,library,"Emby.Naming.Common.NamingOptions","System.Boolean");
Check("Emby.Providers.MediaInfo.FFProbeSubtitleInfo", ".ctor", "System.Void","MediaBrowser.Controller.MediaEncoding.IMediaProbeManager");
Check("Emby.Providers.MediaInfo.FFProbeSubtitleInfo", "UpdateExternalSubtitleStream",
    "System.Threading.Tasks.Task`1<System.Boolean>", item,"MediaBrowser.Model.Entities.MediaStream",
    "MediaBrowser.Controller.Providers.MetadataRefreshOptions",library,token);
Check("Emby.Providers.Markers.AudioFingerprintManager", ".ctor", "System.Void",
    "MediaBrowser.Model.IO.IFileSystem","MediaBrowser.Model.Logging.ILogger","MediaBrowser.Common.Configuration.IApplicationPaths",
    "MediaBrowser.Controller.MediaEncoding.IFfmpegManager","MediaBrowser.Controller.MediaEncoding.IMediaEncoder",
    "MediaBrowser.Model.IO.IMediaMountManager","MediaBrowser.Model.Serialization.IJsonSerializer","MediaBrowser.Controller.IServerApplicationHost");
Check("Emby.Providers.Markers.AudioFingerprintManager", "CreateTitleFingerprint",
    "System.Threading.Tasks.Task`1<System.Tuple`2<System.String,System.Boolean>>",episode,library,directory,token);
Check("Emby.Providers.Markers.AudioFingerprintManager", "GetAllFingerprintFilesForSeason",
    "System.Threading.Tasks.Task`1<Emby.Providers.Markers.SeasonFingerprintInfo>",season,episode+"[]",library,directory,token);
Check("Emby.Providers.Markers.AudioFingerprintManager", "UpdateSequencesForSeason", "System.Void",season,
    "Emby.Providers.Markers.SeasonFingerprintInfo",episode,library,directory,token);
