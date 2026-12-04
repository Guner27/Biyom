Console.OutputEncoding = System.Text.Encoding.UTF8;

bool showStages = args.Any(arg => arg.EndsWith("v=BiyoMTest01", StringComparison.Ordinal));
if (args.Length == 1 && args[0] is "--version" or "-version")
{
    Console.WriteLine("Test aracı");
    return;
}

if (args.Any(arg => arg == "https://music.youtube.com/watch?v=BiyomSong01"))
{
    if (args.Contains("--dump-single-json"))
    {
        Console.WriteLine("""
            {"track":"Parça","artist":"Sanatçı","album":"Albüm","release_year":2024,
             "thumbnail":"https://lh3.googleusercontent.com/cover","filesize":64,
             "formats":[
                {"format_id":"140","ext":"m4a","vcodec":"none","acodec":"mp4a.40.2","abr":129},
                {"format_id":"251","ext":"webm","vcodec":"none","acodec":"opus","abr":131}]}
            """);
        return;
    }
    var selector = args[Array.IndexOf(args, "-f") + 1];
    var output = selector switch
    {
        """ba[format_id="140"][ext=m4a]""" => (Extension: "m4a", Id: "140"),
        """ba[format_id="251"][ext=webm]""" => (Extension: "webm", Id: "251"),
        _ => throw new Exception("Invalid original audio selector.")
    };
    if (args.Any(arg => arg is "--extract-audio" or "--merge-output-format" or "--remux-video") ||
        args[Array.IndexOf(args, "--fixup") + 1] != "never")
        throw new Exception("Original audio must go through without conversion.");
    var pathToAudio = args[Array.IndexOf(args, "-o") + 1].Replace("%(ext)s", output.Extension);
    await File.WriteAllTextAsync(pathToAudio, "ORIGINAL-AUDIO-" + output.Id);
    Console.WriteLine(pathToAudio);
    return;
}
bool selectedTracks = args.Any(arg => arg.EndsWith("v=BiyomSubs01", StringComparison.Ordinal) || arg.EndsWith("v=BiyomSubs02", StringComparison.Ordinal));
if (selectedTracks)
{
    const string captions = "WEBVTT\r\nKind: captions\r\n\r\n" +
        "00:00:00.100 --> 00:00:00.200\r\n\r\n" +
        "00:00:00.250 --> 00:00:00.800\r\n \r\nBirinci\r\n\r\n" +
        "00:00:01.250 --> 00:00:01.900\r\nİkinci\r\n";
    if (args.Contains("--dump-single-json"))
    {
        if (args.Contains("-f") && !args.Contains("--audio-multistreams")) throw new Exception("Multiple audio estimate options missing.");
        Console.WriteLine("""
            {"duration":5,"filesize":100000,"formats":[
            {"height":180,"format_id":"video","vcodec":"avc1","acodec":"none","ext":"mp4"},
            {"format_id":"audio-tr","vcodec":"none","acodec":"aac","ext":"m4a","language":"tr"},
            {"format_id":"audio-en","vcodec":"none","acodec":"aac","ext":"m4a","language":"en"}],
            "subtitles":{"tr":[{"ext":"vtt","name":"Türkçe"}]},
            "automatic_captions":{"tr":[{"ext":"vtt","name":"Türkçe"}]}}
            """);
        return;
    }
    string outputTemplate = args[Array.IndexOf(args, "-o") + 1];
    if (args.Contains("--skip-download"))
    {
        if (args[Array.IndexOf(args, "--sub-langs") + 1] != "^tr$") throw new Exception("Loose subtitle match.");
        bool automatic = args.Contains("--write-auto-subs");
        if (!automatic && !args.Contains("--write-subs")) throw new Exception("Subtitle type missing.");
        if (automatic && args.Any(arg => arg.EndsWith("v=BiyomSubs02", StringComparison.Ordinal))) return;
        await File.WriteAllTextAsync(outputTemplate.Replace(".%(ext)s", ".tr.vtt"), captions);
        return;
    }
    string selector = args[Array.IndexOf(args, "-f") + 1];
    if (!args.Contains("--audio-multistreams") || selector != "bv*[format_id=\"video\"]+ba[format_id=\"audio-tr\"]+ba[format_id=\"audio-en\"]")
        throw new Exception("Multiple audio selection did not survive.");
    string output = outputTemplate.Replace("%(ext)s", "mkv");
    File.Copy(Environment.GetEnvironmentVariable("BIYOM_YOUTUBE_TEST_MEDIA")!, output, overwrite: true);
    Console.WriteLine(output);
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
    if (format != "mp3" || bitrate is not ("320K" or "256K" or "128K") || args[Array.IndexOf(args, "-f") + 1] != "ba/b" ||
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

