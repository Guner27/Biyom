Console.OutputEncoding = System.Text.Encoding.UTF8;

bool showStages = args.Any(arg => arg.EndsWith("v=BiyoMTest01", StringComparison.Ordinal));
if (args.Length == 1 && args[0] is "--version" or "-version")
{
    Console.WriteLine("Test aracı");
    return;
}

if(args.Contains("--dump-single-json")){
 if(args.Any(arg=>arg.Contains("D1skFull_01"))){
  Console.WriteLine("""{"requested_formats":[{"filesize":2000000000000000},{"filesize_approx":1000000000000000}]}""");
  return;
 }
 if (showStages)
 {
  Console.WriteLine("""{"requested_formats":[{"filesize":800},{"filesize":200}]}""");
  return;
 }
 Console.WriteLine("""{"duration":15,"filesize":100000,"formats":[{"height":360,"vcodec":"avc1"},{"height":720,"vcodec":"vp9"},{"height":1080,"vcodec":"av01","has_drm":true},{"vcodec":"none","acodec":"opus"}]}""");
 return;
}
if(!args.Contains("-o")||!args.Contains("-f"))throw new Exception("Missing download arguments.");
var audio = args.Contains("--extract-audio");
var format = args[Array.IndexOf(args, audio ? "--audio-format" : "--merge-output-format") + 1];
var result = "FAKE-MERGE-TEST-ONLY";
if (audio)
{
    string bitrate = args[Array.IndexOf(args, "--audio-quality") + 1];
    if (format != "mp3" || bitrate is not ("320K" or "256K") || args[Array.IndexOf(args, "-f") + 1] != "ba/b" ||
        args[Array.IndexOf(args, "--postprocessor-args") + 1] != "ExtractAudio+ffmpeg_o:-ar 48000" || args.Contains("--remux-video"))
        throw new Exception("Invalid audio arguments.");
    result = "FAKE-MP3-TEST-ONLY-" + bitrate;
}
var path=args[Array.IndexOf(args,"-o")+1].Replace("%(ext)s",format);
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
if (showStages)
{
    Console.Error.WriteLine("BIYOM-PROGRESS:200|800.5|avc1|none|downloading|video-1|2|8");
    await Task.Delay(1600);
    Console.Error.WriteLine("BIYOM-PROGRESS:NA|800|avc1|none|finished|video-1|NA|NA");
    await Task.Delay(1600);
    Console.Error.WriteLine("BIYOM-PROGRESS:100|200|none|opus|downloading|audio-1|NA|NA");
    await Task.Delay(1600);
    Console.Error.WriteLine("BIYOM-PROGRESS:200|200|none|opus|finished|audio-1|NA|NA");
    Console.Error.WriteLine("BIYOM-POST:Merger");
    await Task.Delay(1700);
}
else Console.Error.WriteLine("BIYOM-PROGRESS:20|20|avc1|opus|finished|fixture|NA|NA");
await File.WriteAllTextAsync(path, result);
Console.WriteLine(path);

