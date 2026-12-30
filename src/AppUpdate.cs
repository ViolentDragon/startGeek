using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Qige
{
    internal enum UpdateSource { Auto, GitHub, GitHubMirror, Gitee }

    internal class UpdateAsset
    {
        internal string Hash;
        internal long Size;
        internal Uri Download;
        internal Uri[] Fallbacks=new Uri[0];
        internal bool Automatic;
    }

    internal sealed class UpdateRelease : UpdateAsset
    {
        internal Version Version;
        internal UpdateAsset Delta;
        internal bool SeparateUpdates;
        internal string Changes;
    }

    internal sealed class UpdateProgress
    {
        internal readonly long Received, Total;
        internal readonly bool IsDelta;
        internal int Percent { get { return Total>0 ? (int)(Received*100/Total) : 0; } }
        internal string Kind { get { return IsDelta ? "差量包" : "完整包"; } }
        internal string Size { get { return FormatBytes(Total); } }
        internal string Amount { get { return FormatBytes(Received)+" / "+Size; } }
        internal readonly string Channel;
        internal readonly long BytesPerSecond;
        internal string Speed { get { return FormatBytes(BytesPerSecond)+"/s"; } }
        internal string Connection { get { return Channel==null ? Speed : Channel+"  ·  "+Speed; } }
        internal string Label { get { return Kind+"  "+Amount+"  ·  "+Percent+"%\n"+Connection; } }

        internal UpdateProgress(UpdateAsset asset,long received,Uri url=null,long bytesPerSecond=0)
        {
            IsDelta=!(asset is UpdateRelease);
            // The current request can be a fallback, even for a manually chosen source.
            url=url ?? asset.Download;
            if(url!=null) Channel=url.Host=="github.com" || url.Host=="raw.githubusercontent.com" ? "GitHub" : url.Host=="gitee.com" ? "Gitee" :
                url.Host=="gh-proxy.com" ? "国内镜像" : url.Host;
            BytesPerSecond=bytesPerSecond;
            Received=received;
            Total=asset.Size;
        }

        internal static UpdateProgress Initial(UpdateRelease release)
        {
            return new UpdateProgress(release.Delta ?? release,0);
        }

        private static string FormatBytes(long bytes)
        {
            if(bytes<1024) return bytes+" B";
            if(bytes<1024*1024) return (bytes/1024.0).ToString("0.##",CultureInfo.InvariantCulture)+" KB";
            return (bytes/1048576.0).ToString("0.##",CultureInfo.InvariantCulture)+" MB";
        }
    }

    internal static class AppUpdate
    {
        internal const string ProjectUrl="https://github.com/ViolentDragon/startGeek";
        internal const string GiteeUrl="https://gitee.com/silencedragon/start-geek";
        internal const string GitHubUpdates="https://raw.githubusercontent.com/ViolentDragon/startGeek/qige-updates/";
        private const string GiteeFeed="https://gitee.com/api/v5/repos/silencedragon/start-geek/branches/qige-updates";
        private const string Mirror="https://gh-proxy.com/";
        internal const string InstallArgument="--install-update", CleanupArgument="--updated";
        private const string StagePrefix=".qige-update-", PackageName="Qige.exe", WorkerName="apply.exe", BackupName="previous.exe";
        private const string PatchName="update.delta";
        private const long MaxPackageSize=256L*1024*1024;

        internal static Version CurrentVersion
        {
            get { var v=Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major,v.Minor,v.Build); }
        }

        // Keep the installed file's path and name even when launched through a shortcut or from another directory.
        internal static string InstallationPath { get { return Path.GetFullPath(Assembly.GetExecutingAssembly().Location); } }

        private static HttpClient CreateClient()
        {
            var client=new HttpClient(new HttpClientHandler { SslProtocols=SslProtocols.Tls12, AllowAutoRedirect=false })
                { Timeout=TimeSpan.FromSeconds(40), MaxResponseContentBufferSize=1024*1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Qige/"+CurrentVersion);
            return client;
        }

        internal static Task<UpdateRelease> Check(CancellationToken token)
        {
            return Check(token,CurrentVersion);
        }

        // The standalone assistant can be newer or older than the selected launcher.
        internal static Task<UpdateRelease> Check(CancellationToken token,Version installed)
        {
            return Check(token,installed,UpdateSource.Auto);
        }

        internal static async Task<UpdateRelease> Check(CancellationToken token,Version installed,UpdateSource source)
        {
            using(var client=CreateClient())
            {
                // Revalidate both the latest-release API and its fallback manifest.
                client.DefaultRequestHeaders.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue { NoCache=true };
                return await CheckLatest(client,token,installed,source).ConfigureAwait(false);
            }
        }

        internal static async Task<UpdateRelease> CheckLatest(HttpClient client,CancellationToken token,Version installed,
            UpdateSource source=UpdateSource.Auto)
        {
            if(source!=UpdateSource.Gitee)
            {
                try
                {
                    using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        deadline.CancelAfter(TimeSpan.FromSeconds(source==UpdateSource.Auto ? 8 : 15));
                        var release=await CheckGitHub(client,deadline.Token,installed).ConfigureAwait(false);
                        return Route(release,source);
                    }
                }
                catch(HttpRequestException) { token.ThrowIfCancellationRequested(); }
                catch(OperationCanceledException) { token.ThrowIfCancellationRequested(); }
            }
            // Only a first-party repository may supply the expected hashes. Never trust proxy metadata.
            string files=null;
            try
            {
                FeedBranch branch;
                using(var response=await OpenDownload(client,new Uri(GiteeFeed),token,HttpCompletionOption.ResponseContentRead).ConfigureAwait(false))
                using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    branch=(FeedBranch)new DataContractJsonSerializer(typeof(FeedBranch)).ReadObject(stream);
                var sha=branch==null || branch.Commit==null ? null : branch.Commit.Sha;
                if(sha==null || sha.Length!=40 || !sha.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Gitee 未返回有效的更新提交。");
                files=GiteeUrl+"/raw/"+sha+"/";
            }
            catch(HttpRequestException)
            {
                // The anonymous API can be rate limited while the public manifest is still available.
                token.ThrowIfCancellationRequested();
            }
            var manifest=new Uri((files ?? GiteeUrl+"/raw/qige-updates/")+"Qige-update.json");
            using(var response=await OpenDownload(client,manifest,token,HttpCompletionOption.ResponseContentRead).ConfigureAwait(false))
            using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                return Route(ReadRelease(stream,installed),source==UpdateSource.Auto ? source : UpdateSource.Gitee,files);
            }
        }

        internal static UpdateRelease Route(UpdateRelease release,UpdateSource source,string pinnedFiles=null)
        {
            foreach(var asset in new UpdateAsset[]{release,release.Delta})
            {
                if(asset==null) continue;
                var name=asset.Download.Segments.Last();
                var path="/releases/download/v"+release.Version+"/"+name;
                bool separate=asset!=release && release.SeparateUpdates;
                var github=new Uri(separate ? GitHubUpdates+name : ProjectUrl+path);
                var mirror=new Uri(Mirror+github.AbsoluteUri);
                // Full packages always come from Releases. Pin Gitee updates when its API is available.
                var gitee=new Uri(separate ? (pinnedFiles ?? GiteeUrl+"/raw/qige-updates/")+name : GiteeUrl+path);
                asset.Automatic=source==UpdateSource.Auto;
                asset.Download=source==UpdateSource.Gitee ? gitee :
                    source==UpdateSource.GitHubMirror ? mirror : github;
                asset.Fallbacks=asset.Automatic ? new[]{mirror,gitee} :
                    source==UpdateSource.Gitee && separate ? new[]{github} :
                    source==UpdateSource.Gitee && asset!=release && pinnedFiles!=null ? new[]{new Uri(pinnedFiles+name)} :
                    new[]{source==UpdateSource.GitHubMirror ? github : mirror};
            }
            return release;
        }

        private static async Task<UpdateRelease> CheckGitHub(HttpClient client,CancellationToken token,Version installed)
        {
            UpdateRelease latest=null;
            try
            {
                using(var request=new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/repos/ViolentDragon/startGeek/releases/latest"))
                {
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    request.Headers.Add("X-GitHub-Api-Version","2022-11-28");
                    using(var response=await client.SendAsync(request,token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false)) latest=ReadRelease(stream,installed);
                    }
                }
            }
            catch(HttpRequestException) { token.ThrowIfCancellationRequested(); }
            catch(OperationCanceledException) { token.ThrowIfCancellationRequested(); }

            if(latest==null) return await ReadGitHubFeed(client,installed,token).ConfigureAwait(false);
            if(latest.Delta!=null || latest.Version<installed) return latest;
            // The release may be live before the update branch. Never pair different builds.
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    var feed=await ReadGitHubFeed(client,installed,deadline.Token).ConfigureAwait(false);
                    if(feed.Version==latest.Version && feed.Size==latest.Size &&
                        String.Equals(feed.Hash,latest.Hash,StringComparison.OrdinalIgnoreCase)) return feed;
                }
                catch(Exception error)
                {
                    token.ThrowIfCancellationRequested();
                    if(!(error is HttpRequestException || error is OperationCanceledException || error is IOException ||
                        error is InvalidDataException || error is SerializationException || error is InvalidOperationException)) throw;
                }
            }
            return latest;
        }

        private static async Task<UpdateRelease> ReadGitHubFeed(HttpClient client,Version installed,CancellationToken token)
        {
            var manifest=new Uri(GitHubUpdates+"Qige-update.json");
            using(var response=await OpenDownload(client,manifest,token,HttpCompletionOption.ResponseContentRead).ConfigureAwait(false))
            using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false)) return ReadRelease(stream,installed);
        }

        private static bool TryVersion(string tag,out Version version)
        {
            version=null;
            if(UpdateEngine.Parse!=null)
            {
                UpdateEngine.Numbers numbers;
                if(tag==null || UpdateEngine.Parse(tag,tag.Length,out numbers)==0) return false;
                version=new Version(numbers.Major,numbers.Minor,numbers.Build);
                return true;
            }
            return !String.IsNullOrEmpty(tag) && tag[0]=='v' && Version.TryParse(tag.Substring(1),out version) &&
                version.Build>=0 && version.Revision<0 && tag=="v"+version.ToString(3);
        }

        private static bool IsHash(string hash)
        {
            return hash!=null && hash.Length==64 && hash.All(c=>(c>='0' && c<='9') || (c>='a' && c<='f') || (c>='A' && c<='F'));
        }

        internal static UpdateRelease FromMetadata(Version version,long size,string hash,
            long deltaSize=0,string deltaHash=null,Version installed=null,bool separate=false)
        {
            if(version==null || version.Build<0 || version.Revision>=0 || version.Major>65534 || version.Minor>65534 ||
                version.Build>65534 || size<=0 || size>MaxPackageSize || !IsHash(hash)) return null;
            string directory=ProjectUrl+"/releases/download/v"+version+"/";
            var result=new UpdateRelease { Version=version, Size=size, Hash=hash, Download=new Uri(directory+PackageName), SeparateUpdates=separate };
            var source=installed ?? CurrentVersion;
            if(UpdateDelta.Supports(source,version,separate) && deltaSize>0 && deltaSize<size && IsHash(deltaHash))
                result.Delta=new UpdateAsset { Size=deltaSize, Hash=deltaHash, Download=new Uri(directory+UpdateDelta.AssetName(source)) };
            return result;
        }

        internal static UpdateRelease ReadRelease(Stream stream,Version installed=null)
        {
            var release=(ReleaseInfo)new DataContractJsonSerializer(typeof(ReleaseInfo)).ReadObject(stream);
            Version version;
            if(release==null || release.Draft || release.Prerelease || !TryVersion(release.Tag,out version))
                throw new InvalidDataException("更新源未返回有效的正式版本。");
            string directory=ProjectUrl+"/releases/download/"+release.Tag+"/";
            var assets=release.Assets ?? new AssetInfo[0];
            var asset=assets.SingleOrDefault(a=>a!=null && a.Name==PackageName);
            string deltaName=UpdateDelta.AssetName(installed ?? CurrentVersion);
            var delta=assets.FirstOrDefault(a=>a!=null && a.Name==deltaName);
            bool separate=release.UpdateBranch=="qige-updates";
            var result=asset==null ? null : FromMetadata(version,asset.Size,AssetHash(asset,directory),
                delta==null ? 0 : delta.Size,AssetHash(delta,separate ? GitHubUpdates : directory),installed,separate);
            if(result==null) throw new InvalidDataException("最新版安装包尚未就绪或缺少有效的校验信息。");
            // History is independent of the installed version. Older feeds contained raw commit subjects.
            var changes=new System.Collections.Generic.SortedDictionary<Version,string>();
            var entries=release.ChangeFormat=="product" ? release.Changes : null;
            foreach(var entry in entries ?? new ChangeInfo[0])
            {
                Version item;
                if(entry==null || String.IsNullOrWhiteSpace(entry.Summary) || !TryVersion(entry.Tag,out item) || item>version) continue;
                changes[item]=entry.Summary.Replace('\n',' ').Replace('\r',' ').Trim();
            }
            result.Changes=String.Join("\n",changes.Reverse().Select(row=>"v"+row.Key+"    "+row.Value));
            if(separate && result.Delta!=null) result.Delta.Download=new Uri(GitHubUpdates+deltaName);
            return result;
        }

        private static string AssetHash(AssetInfo asset,string directory)
        {
            if(asset==null || asset.State!="uploaded" || !String.Equals(asset.Url,directory+asset.Name,StringComparison.OrdinalIgnoreCase) ||
                asset.Digest==null || !asset.Digest.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase)) return null;
            return asset.Digest.Substring(7);
        }

        private static bool AllowedDownload(Uri uri,Uri origin)
        {
            if(!uri.IsAbsoluteUri || uri.Scheme!=Uri.UriSchemeHttps || !uri.IsDefaultPort || !String.IsNullOrEmpty(uri.UserInfo)) return false;
            if(origin.Host=="gitee.com")
                return uri.Host=="gitee.com" || uri.Host=="foruda.gitee.com" ||
                    uri.Host=="raw.giteeusercontent.com" || uri.Host=="giteeusercontent.com";
            if(origin.Host=="raw.githubusercontent.com")
                return uri.AbsoluteUri.StartsWith(GitHubUpdates,StringComparison.Ordinal);
            if(uri.Host=="gh-proxy.com")
                return origin.Host==uri.Host && (uri.AbsoluteUri.StartsWith(Mirror+ProjectUrl+"/releases/download/",StringComparison.Ordinal) ||
                    uri.AbsoluteUri.StartsWith(Mirror+GitHubUpdates,StringComparison.Ordinal));
            return uri.Host=="github.com" || uri.Host=="release-assets.githubusercontent.com" ||
                uri.Host=="objects.githubusercontent.com" || uri.Host=="github-releases.githubusercontent.com";
        }

        private static async Task<HttpResponseMessage> OpenDownload(HttpClient client,Uri uri,CancellationToken token,
            HttpCompletionOption completion=HttpCompletionOption.ResponseHeadersRead,long offset=0)
        {
            var origin=uri;
            for(int redirects=0;redirects<6;redirects++)
            {
                if(!AllowedDownload(uri,origin)) throw new InvalidDataException("安装包下载地址不受信任。");
                HttpResponseMessage response;
                using(var request=new HttpRequestMessage(HttpMethod.Get,uri))
                {
                    if(offset>0) request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(offset,null);
                    response=await client.SendAsync(request,completion,token).ConfigureAwait(false);
                }
                int status=(int)response.StatusCode;
                if(status>=300 && status<400 && response.Headers.Location!=null)
                {
                    uri=new Uri(uri,response.Headers.Location);
                    response.Dispose();
                    continue;
                }
                try
                {
                    if(offset>0 && status==416) throw new InvalidDataException("下载源不支持当前续传位置。");
                    response.EnsureSuccessStatusCode();
                    return response;
                }
                catch { response.Dispose(); throw; }
            }
            throw new InvalidDataException("安装包下载地址重定向次数过多。");
        }

        private const int SampleSeconds=8;
        internal static bool IsSlow(long bytes,TimeSpan elapsed,long remaining)
        {
            if(UpdateEngine.Slow!=null) return UpdateEngine.Slow(bytes,elapsed.TotalSeconds,remaining)!=0;
            if(elapsed.TotalSeconds<SampleSeconds) return false;
            double rate=bytes/elapsed.TotalSeconds;
            // Avoid a new connection when this one is already close to finishing.
            return rate<256*1024 && remaining>rate*5;
        }

        private static async Task Fetch(HttpClient client,UpdateAsset asset,string path,IProgress<UpdateProgress> progress,CancellationToken token)
        {
            long offset=0;
            for(int index=0;index<=asset.Fallbacks.Length;index++)
            {
                token.ThrowIfCancellationRequested();
                var url=index==0 ? asset.Download : asset.Fallbacks[index-1];
                bool last=index==asset.Fallbacks.Length;
                try
                {
                    await Transfer(client,asset,url,path,progress,token,offset,asset.Automatic && !last).ConfigureAwait(false);
                    // Verify the assembled package once, including any resumed prefix.
                    // The install worker still rechecks its inputs before replacing a file.
                    await Task.Run(()=>{
                        var full=asset as UpdateRelease;
                        if(full!=null) VerifyPackage(path,full.Version,full.Hash);
                        else VerifyHash(path,asset.Hash);
                    },token).ConfigureAwait(false);
                    return;
                }
                catch(Exception error)
                {
                    token.ThrowIfCancellationRequested();
                    bool invalid=error is InvalidDataException;
                    if(!(invalid || error is HttpRequestException || error is IOException ||
                        error is OperationCanceledException || error is ObjectDisposedException)) throw;
                    // A bad prefix or an unsupported Range gets one clean attempt on this server.
                    long bytes=asset.Automatic && !invalid && !last && File.Exists(path) ? new FileInfo(path).Length : 0;
                    long next=UpdateEngine.Resume!=null ?
                        UpdateEngine.Resume(offset,bytes,asset.Size,(invalid ? 1 : 0)|(last ? 2 : 0)|(asset.Automatic ? 4 : 0)) :
                        invalid && offset>0 ? -2 : last ? -1 : bytes>=asset.Size ? 0 : bytes;
                    if(next==-1) throw;
                    if(next==-2) index--;
                    offset=Math.Max(0,next);
                    if(offset==0) File.Delete(path);
                }
            }
        }

        // Each request has its own clock and byte baseline. A resumed prefix is never counted as new traffic.
        private sealed class TransferMeter : IDisposable
        {
            private readonly UpdateAsset asset;
            private readonly Uri url;
            private readonly IProgress<UpdateProgress> progress;
            private readonly Stopwatch clock=Stopwatch.StartNew();
            private readonly Timer timer;
            private long received,previous,baseline;
            private TimeSpan previousTime,baselineTime;
            private bool stopped;

            internal TransferMeter(UpdateAsset asset,Uri url,long offset,IProgress<UpdateProgress> progress)
            {
                this.asset=asset;
                this.url=url;
                this.progress=progress;
                received=previous=baseline=offset;
                timer=new Timer(_=>Publish(false),null,500,500);
            }

            internal void Record(long total)
            {
                Interlocked.Exchange(ref received,total);
                if(total==asset.Size) Publish(true);
            }

            private void Publish(bool complete)
            {
                lock(clock)
                {
                    if(stopped) return;
                    long total=Interlocked.Read(ref received);
                    var now=clock.Elapsed;
                    // Two half-second samples smooth bursts and fall to zero when reads stall.
                    double seconds=Math.Max(.001,(now-baselineTime).TotalSeconds);
                    long rate=(long)((total-baseline)/seconds);
                    baseline=previous;
                    baselineTime=previousTime;
                    previous=total;
                    previousTime=now;
                    stopped=complete || total==asset.Size;
                    progress.Report(new UpdateProgress(asset,total,url,rate));
                }
            }

            public void Dispose()
            {
                // Finish any in-flight report before the next source announces itself.
                lock(clock) stopped=true;
                timer.Dispose();
            }
        }

        private static async Task Transfer(HttpClient client,UpdateAsset asset,Uri url,string path,IProgress<UpdateProgress> progress,
            CancellationToken token,long offset,bool monitor)
        {
            if(progress!=null) progress.Report(new UpdateProgress(asset,offset,url));
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(monitor ? SampleSeconds : 20));
                var cancellation=timeout.Token;
                using(var response=await OpenDownload(client,url,cancellation,offset:offset).ConfigureAwait(false))
                using(cancellation.Register(response.Dispose))
                using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using(var output=new FileStream(path,offset>0 ? FileMode.Open : FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                {
                    if((int)response.StatusCode==206)
                    {
                        var range=response.Content.Headers.ContentRange;
                        if(range==null || range.Unit!="bytes" || range.From!=offset || range.To!=asset.Size-1 ||
                            range.Length!=asset.Size || output.Length!=offset)
                            throw new InvalidDataException("续传范围与安装包不符。");
                        output.Position=offset;
                    }
                    else if(offset>0)
                    {
                        output.SetLength(0);
                        offset=0;
                        if(progress!=null) progress.Report(new UpdateProgress(asset,0,url));
                    }
                    long total=offset, sampleStart=offset;
                    int read;
                    var timer=Stopwatch.StartNew();
                    var buffer=new byte[65536];
                    using(var meter=progress==null ? null : new TransferMeter(asset,url,offset,progress))
                    while((read=await input.ReadAsync(buffer,0,buffer.Length,cancellation).ConfigureAwait(false))!=0)
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(monitor ? SampleSeconds : 30));
                        total+=read;
                        if(total>asset.Size) throw new InvalidDataException("安装包大小与发布信息不符。");
                        await output.WriteAsync(buffer,0,read,cancellation).ConfigureAwait(false);
                        if(meter!=null) meter.Record(total);
                        if(monitor && timer.Elapsed.TotalSeconds>=SampleSeconds)
                        {
                            if(IsSlow(total-sampleStart,timer.Elapsed,asset.Size-total)) throw new IOException("当前更新源下载速度较慢。");
                            sampleStart=total;
                            timer.Restart();
                        }
                    }
                    if(total!=asset.Size) throw new EndOfStreamException("安装包下载不完整。");
                }
            }
        }

        private static async Task<bool> TryDelta(HttpClient client,UpdateRelease release,string target,string package,
            IProgress<UpdateProgress> progress,CancellationToken token)
        {
            if(release.Delta==null) return false;
            string patch=Path.Combine(Path.GetDirectoryName(package),PatchName);
            try
            {
                await Fetch(client,release.Delta,patch,progress,token).ConfigureAwait(false);
                await Task.Run(()=>{
                    token.ThrowIfCancellationRequested();
                    UpdateDelta.Apply(target,patch,package);
                    token.ThrowIfCancellationRequested();
                    VerifyPackage(package,release.Version,release.Hash);
                },token).ConfigureAwait(false);
                return true;
            }
            catch(Exception error)
            {
                token.ThrowIfCancellationRequested();
                if(!(error is IOException || error is InvalidDataException || error is HttpRequestException ||
                    error is OperationCanceledException || error is System.ComponentModel.Win32Exception ||
                    error is DllNotFoundException || error is EntryPointNotFoundException)) throw;
                // A missing patch, a locally rebuilt executable or a damaged result can still use the full release.
                File.Delete(package);
                return false;
            }
            finally { File.Delete(patch); }
        }

        // Both the launcher and the standalone upgrade assistant stage the same verified bytes.
        internal static async Task DownloadPackage(UpdateRelease release,string target,string package,IProgress<UpdateProgress> progress,
            CancellationToken token,HttpClient transport=null)
        {
            using(var client=transport ?? CreateClient())
            {
                if(await TryDelta(client,release,target,package,progress,token).ConfigureAwait(false)) return;
                await Fetch(client,release,package,progress,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
        }

        internal static async Task<PreparedUpdate> Download(UpdateRelease release,string target,IProgress<UpdateProgress> progress,CancellationToken token,HttpClient transport=null)
        {
            target=Path.GetFullPath(target);
            string stage=Path.Combine(Path.GetDirectoryName(target),StagePrefix+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                string package=Path.Combine(stage,PackageName);
                await DownloadPackage(release,target,package,progress,token,transport).ConfigureAwait(false);
                // Run the assistant built into the verified NEW version. Keep the install
                // payload separate so it can be moved while the assistant is running.
                return await Task.Run(()=>{
                    File.Copy(package,Path.Combine(stage,WorkerName));
                    var prepared=new PreparedUpdate(stage,target,release);
                    token.ThrowIfCancellationRequested();
                    return prepared;
                },token).ConfigureAwait(false);
            }
            catch { CleanStage(stage); throw; }
        }

        private static string FileHash(string file)
        {
            return BitConverter.ToString(UpdateEngine.FileDigest(file)).Replace("-","");
        }

        private static void VerifyHash(string file,string expectedHash)
        {
            if(!IsHash(expectedHash)) throw new InvalidDataException("安装包校验值无效。");
            if(!String.Equals(FileHash(file),expectedHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包 SHA-256 校验失败，请重新下载。");
        }

        internal static void VerifyPackage(string file,Version version,string expectedHash)
        {
            VerifyHash(file,expectedHash);
            var info=FileVersionInfo.GetVersionInfo(file);
            if(info.ProductName!="启格" || info.FileMajorPart!=version.Major || info.FileMinorPart!=version.Minor ||
                info.FileBuildPart!=version.Build || info.FilePrivatePart!=0)
                throw new InvalidDataException("安装包版本或产品名称与发布信息不符。");
        }

        private static bool IsStageName(string name)
        {
            Guid id;
            return name!=null && name.StartsWith(StagePrefix,StringComparison.Ordinal) &&
                Guid.TryParseExact(name.Substring(StagePrefix.Length),"N",out id);
        }

        private static bool SamePath(string a,string b)
        {
            return String.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);
        }

        internal static void CleanStage(string stage)
        {
            // Only remove files created for this particular update, never recursively delete a directory.
            foreach(string name in new[]{PackageName,BackupName,WorkerName,PatchName})
            {
                string file=Path.Combine(stage,name);
                try
                {
                    // File.Copy and a renamed backup both retain the old executable's read-only flag.
                    if(!File.Exists(file)) continue;
                    var attributes=File.GetAttributes(file);
                    if((attributes & (FileAttributes.ReadOnly|FileAttributes.ReparsePoint))==FileAttributes.ReadOnly)
                        File.SetAttributes(file,attributes & ~FileAttributes.ReadOnly);
                    File.Delete(file);
                }
                catch(IOException){} catch(UnauthorizedAccessException){}
            }
            try { Directory.Delete(stage); } catch(IOException){} catch(UnauthorizedAccessException){}
        }

        internal sealed class PreparedUpdate : IDisposable
        {
            private readonly string stage,target,originalHash;
            private readonly UpdateRelease release;
            private bool started;

            internal PreparedUpdate(string stage,string target,UpdateRelease release)
            { this.stage=stage;this.target=target;this.release=release;originalHash=FileHash(target); }

            internal void Start()
            {
                if(started || release.Version<=CurrentVersion) throw new InvalidOperationException("请重新检查更新。");
                string assistant=Path.Combine(stage,WorkerName);
                if((File.GetAttributes(stage) & FileAttributes.ReparsePoint)!=0 ||
                    (File.GetAttributes(assistant) & FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("升级助手路径无效，请重新下载。");
                // A background download may have been waiting for the user for a long time.
                // Hold the file open against writes and replacement until CreateProcess returns.
                using(File.OpenRead(assistant))
                using(var parent=Process.GetCurrentProcess())
                {
                    VerifyPackage(assistant,release.Version,release.Hash);
                    string arguments=InstallArgument+" "+parent.Id.ToString(CultureInfo.InvariantCulture)+" "+
                        parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)+
                        " \""+target+"\" v"+release.Version+" "+release.Hash+" v"+CurrentVersion+" "+originalHash;
                    using(var worker=Process.Start(new ProcessStartInfo(assistant,arguments)
                        { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=Path.GetDirectoryName(target) }))
                    {
                        if(worker==null) throw new InvalidOperationException("无法启动内置升级助手。");
                        started=true;
                    }
                }
            }

            public void Dispose() { if(!started) CleanStage(stage); }
        }

        private static void WaitForParent(int id,long startTicks,string target)
        {
            Process parent;
            try { parent=Process.GetProcessById(id); }
            catch(ArgumentException) { return; }
            using(parent)
            {
                try
                {
                    if(parent.HasExited || parent.StartTime.ToUniversalTime().Ticks!=startTicks) return;
                    if(!SamePath(parent.MainModule.FileName,target)) throw new InvalidDataException("待更新程序路径不匹配。");
                }
                catch(InvalidOperationException) { if(parent.HasExited) return; throw; }
                catch(System.ComponentModel.Win32Exception) { if(parent.HasExited) return; throw; }
                if(!parent.WaitForExit(60000)) throw new IOException("启格未能及时退出，请重新尝试更新。");
            }
        }

        private static Process Restart(string target,string stage)
        {
            using(var worker=Process.GetCurrentProcess())
                return Process.Start(new ProcessStartInfo(target,stage==null ? "" : CleanupArgument+" "+Path.GetFileName(stage)+" "+worker.Id)
                    { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(target) });
        }

        private static void SwapFiles(string package,string target,string backup)
        {
            if(UpdateEngine.Replace!=null)
            {
                int error=UpdateEngine.Replace(package,target,backup);
                if(error==0) return;
                var reason=new System.ComponentModel.Win32Exception(error);
                if(error==5) throw new UnauthorizedAccessException(reason.Message,reason);
                throw new IOException(reason.Message,reason);
            }
            try { File.Replace(package,target,backup); }
            catch(UnauthorizedAccessException)
            {
                // ReplaceFile can be denied on read-only executables even when both
                // renames are allowed. The stage is on the same volume as the target.
                if(File.Exists(backup) || !File.Exists(package) || !File.Exists(target)) throw;
                File.Move(target,backup);
                try { File.Move(package,target); }
                catch
                {
                    // Never overwrite a file another process put at the target.
                    File.Move(backup,target);
                    throw;
                }
            }
        }

        internal static void ReplaceWhenUnlocked(string package,string target,string backup)
        {
            // A short-lived notification worker or antivirus scan can retain the old executable after the main process exits.
            for(int attempt=0;;attempt++)
            {
                if(File.Exists(backup)) throw new IOException("更新备份位置已被占用。");
                try { SwapFiles(package,target,backup); return; }
                catch(Exception error)
                {
                    if(!(error is IOException || error is UnauthorizedAccessException) || attempt==15 ||
                        File.Exists(backup) || !File.Exists(package) || !File.Exists(target)) throw;
                    Thread.Sleep(400);
                }
            }
        }

        private static string InstallError(string step,string target,Exception error)
        {
            var cause=error.GetBaseException();
            int code=cause.HResult & 0xffff;
            string reason=cause.Message;
            if(cause is UnauthorizedAccessException || cause.HResult==unchecked((int)0x80070005))
                reason="访问被拒绝。请确认当前账户可以修改程序文件及其所在文件夹。";
            else if(cause is IOException && (code==32 || code==33))
                reason="文件仍被占用。请关闭其他正在使用此文件的程序后重试。";
            return "更新未完成，"+step+"失败。\n"+reason+(target==null ? "" : "\n"+target);
        }

        internal static int Install(string[] args,Action<string> reportError=null,IProgress<string> progress=null)
        {
            string executable=Assembly.GetExecutingAssembly().Location;
            string stage=Path.GetDirectoryName(executable), target=null, backup=Path.Combine(stage,BackupName);
            string step="检查更新参数", package=Path.Combine(stage,PackageName);
            Action<string> begin=name=>{ step=name; if(progress!=null) progress.Report(name); };
            bool originalVerified=false, replacing=false, installed=false;
            try
            {
                int parentId; long startTicks; Version version,originalVersion;
                if(args.Length!=8 || !IsStageName(Path.GetFileName(stage)) || Path.GetFileName(executable)!=WorkerName ||
                    !Int32.TryParse(args[1],out parentId) || parentId<=0 || !Int64.TryParse(args[2],out startTicks) ||
                    !TryVersion(args[4],out version) || version!=CurrentVersion || !IsHash(args[5]) ||
                    !TryVersion(args[6],out originalVersion) || originalVersion>=version || !IsHash(args[7]))
                    throw new InvalidDataException("更新参数无效。");
                target=Path.GetFullPath(args[3]);
                if(!SamePath(Path.GetDirectoryName(target),Path.GetDirectoryName(stage)) ||
                    !String.Equals(Path.GetExtension(target),".exe",StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(stage) & FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("待更新程序位置无效。");
                begin("等待启格退出");
                WaitForParent(parentId,startTicks,target);
                begin("检查原程序");
                if(FileVersionInfo.GetVersionInfo(target).ProductName!="启格" ||
                    (File.GetAttributes(target) & FileAttributes.ReparsePoint)!=0 ||
                    AssemblyName.GetAssemblyName(target).Version!=new Version(originalVersion.Major,originalVersion.Minor,originalVersion.Build,0) ||
                    !String.Equals(FileHash(target),args[7],StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("当前程序版本已变化，请重新检查更新。");
                originalVerified=true;
                begin("校验更新包");
                if((File.GetAttributes(package) & FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("安装包路径无效。");
                VerifyPackage(package,version,args[5]);
                begin("替换原程序");
                if(File.Exists(backup)) throw new IOException("更新备份位置已被占用。");
                replacing=true;
                ReplaceWhenUnlocked(package,target,backup);
                installed=true;
                begin("校验安装结果");
                VerifyPackage(target,version,args[5]);
                begin("启动新版启格");
                using(var next=Restart(target,stage))
                {
                    if(next==null || (next.WaitForExit(1800) && next.ExitCode!=0))
                        throw new IOException("新版程序未正常运行。");
                }
                return 0;
            }
            catch(Exception error)
            {
                string message=InstallError(step,target,error);
                bool restored=true;
                if(replacing && File.Exists(backup))
                {
                    try
                    {
                        if(installed && File.Exists(target)) ReplaceWhenUnlocked(backup,target,package);
                        else File.Move(backup,target);
                        message+="\n已恢复原版本。";
                    }
                    catch(Exception restoreError) { restored=false;message+="\n恢复旧版本失败，备份位置："+backup+"\n"+restoreError.Message; }
                }
                if(originalVerified && restored && File.Exists(target))
                {
                    // Leave an unexpected pre-existing backup untouched.
                    try { using(var previous=Restart(target,File.Exists(backup) ? null : stage)) {} }
                    catch(Exception restartError) { message+="\n请手动打开启格。"+restartError.Message; }
                }
                if(reportError!=null) reportError(message);
                else MessageBox.Show(message,"启格更新",MessageBoxButton.OK,MessageBoxImage.Warning);
                return 1;
            }
        }

        internal static void CleanupAfterRestart(string[] args)
        {
            int workerId;
            if(args.Length!=3 || args[0]!=CleanupArgument || !IsStageName(args[1]) ||
                !Int32.TryParse(args[2],out workerId) || workerId<=0) return;
            string stage=Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),args[1]);
            ThreadPool.QueueUserWorkItem(_=>{
                string assistant=Path.Combine(stage,WorkerName);
                try
                {
                    // The assistant can still be showing an error after restoring the old
                    // launcher. Wait only for the matching process, off the UI thread.
                    using(var worker=Process.GetProcessById(workerId))
                        if(!worker.HasExited && SamePath(worker.MainModule.FileName,assistant))
                            worker.WaitForExit();
                }
                catch(ArgumentException) {}
                catch(System.ComponentModel.Win32Exception) {}
                catch(InvalidOperationException) {}
                // A process may exit during MainModule lookup, and Windows can retain
                // its image lock briefly even after the process handle is signalled.
                for(int attempt=0;attempt<20 && Directory.Exists(stage);attempt++)
                {
                    try
                    {
                        if((File.GetAttributes(stage) & FileAttributes.ReparsePoint)!=0) return;
                        CleanStage(stage);
                        if(!File.Exists(assistant)) return;
                    }
                    catch(IOException) { return; }
                    catch(UnauthorizedAccessException) { return; }
                    Thread.Sleep(150);
                }
            });
        }

        [DataContract]
        private sealed class FeedBranch
        {
            [DataMember(Name="commit")] public FeedCommit Commit { get; set; }
        }

        [DataContract]
        private sealed class FeedCommit
        {
            [DataMember(Name="sha")] public string Sha { get; set; }
        }

        [DataContract]
        private sealed class ReleaseInfo
        {
            [DataMember(Name="tag_name")] public string Tag { get; set; }
            [DataMember(Name="draft")] public bool Draft { get; set; }
            [DataMember(Name="prerelease")] public bool Prerelease { get; set; }
            [DataMember(Name="update_branch")] public string UpdateBranch { get; set; }
            [DataMember(Name="assets")] public AssetInfo[] Assets { get; set; }
            [DataMember(Name="changes")] public ChangeInfo[] Changes { get; set; }
            [DataMember(Name="change_format")] public string ChangeFormat { get; set; }
        }

        [DataContract]
        private sealed class ChangeInfo
        {
            [DataMember(Name="tag_name")] public string Tag { get; set; }
            [DataMember(Name="summary")] public string Summary { get; set; }
        }

        [DataContract]
        private sealed class AssetInfo
        {
            [DataMember(Name="name")] public string Name { get; set; }
            [DataMember(Name="state")] public string State { get; set; }
            [DataMember(Name="size")] public long Size { get; set; }
            [DataMember(Name="digest")] public string Digest { get; set; }
            [DataMember(Name="browser_download_url")] public string Url { get; set; }
        }
    }
}
