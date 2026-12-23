// ================================================================
//  fart.fsx -- a farting sound, synthesized from scratch, in F#.
//  F# is my favorite language: it makes "write some math, get a
//  waveform out the other end" look almost elegant, even when the
//  math in question is a fart.
//
//  No audio assets, no NuGet packages. We build a 16-bit mono PCM
//  WAV file sample-by-sample (descending pitch + lip-buzz tremolo +
//  filtered noise for rasp), write it to a temp file, and play it
//  via a direct P/Invoke to winmm.dll's PlaySound -- the one bit of
//  Windows-only plumbing a fart sound can't really do without.
//
//  Usage (from a shell with the .NET SDK on PATH):
//      dotnet fsi fart.fsx
//      dotnet fsi fart.fsx --count 3 --duration 0.6 --seed 42
// ================================================================

open System
open System.IO
open System.Runtime.InteropServices

[<DllImport("winmm.dll", EntryPoint = "PlaySoundW", SetLastError = true, CharSet = CharSet.Unicode)>]
extern bool private PlaySoundW(string pszSound, IntPtr hmod, uint32 fdwSound)

let private SND_FILENAME = 0x00020000u
let private SND_SYNC = 0x00000000u

/// DSP parameters tuned by ear -- i.e. by trial, error, and a
/// willingness to annoy everyone within earshot of this laptop.
type private FartParams =
    { DurationSeconds: float
      BaseFrequency: float
      SampleRate: int }

/// Synthesize one toot as an array of samples in [-1.0, 1.0].
let private synthesize (p: FartParams) (rng: Random) : float[] =
    let sampleRate = p.SampleRate
    let numSamples = int (float sampleRate * p.DurationSeconds)
    let pitchDropFraction = 0.55
    let buzzRateHz = 40.0 + rng.NextDouble() * 24.0
    let buzzDepth = 0.55
    let noiseAmount = 0.14

    let samples = Array.zeroCreate<float> numSamples
    let mutable noiseState = 0.0

    for i in 0 .. numSamples - 1 do
        let t = float i / float sampleRate
        let progress = t / p.DurationSeconds

        // Envelope: quick-ish attack via a raised sine, gentle overall
        // decay, and a final fade so it doesn't just cut off.
        let mutable envelope =
            (Math.Sin(Math.PI * min 1.0 progress) ** 0.4) * (1.0 - 0.15 * progress)
        if progress > 0.92 then
            envelope <- envelope * (1.0 - (progress - 0.92) / 0.08)

        // Pitch slides downward -- the classic "deflating" tail.
        let freq = p.BaseFrequency * (1.0 - pitchDropFraction * progress)

        // Lip-buzz tremolo: fast amplitude flutter on top of the tone.
        let tremolo = 1.0 - buzzDepth + buzzDepth * (0.5 + 0.5 * Math.Sin(2.0 * Math.PI * buzzRateHz * t))

        // Core tone: stacked harmonics, soft-clipped for rasp rather than purity.
        let phase = 2.0 * Math.PI * freq * t
        let carrierRaw =
            Math.Sin(phase) + 0.45 * Math.Sin(2.0 * phase) + 0.2 * Math.Sin(3.0 * phase)
        let sign = if carrierRaw < 0.0 then -1.0 else 1.0
        let carrier = sign * (Math.Abs(carrierRaw) ** 0.7)

        // Low-pass-filtered noise for a "wet" texture.
        let whiteNoise = rng.NextDouble() * 2.0 - 1.0
        noiseState <- noiseState * 0.85 + whiteNoise * 0.15

        samples.[i] <- envelope * ((1.0 - noiseAmount) * tremolo * carrier + noiseAmount * noiseState * 3.0)

    samples

/// Normalize to just under full scale and pack as 16-bit PCM bytes.
let private toPcm16 (samples: float[]) : byte[] =
    let maxAbs = samples |> Array.fold (fun acc s -> max acc (Math.Abs s)) 0.0001
    let scale = 0.9 / maxAbs
    let bytes = Array.zeroCreate<byte> (samples.Length * 2)
    for i in 0 .. samples.Length - 1 do
        let v = int (Math.Round(samples.[i] * scale * 32767.0))
        let v = Math.Max(-32768, Math.Min(32767, v))
        let b = BitConverter.GetBytes(int16 v)
        bytes.[i * 2] <- b.[0]
        bytes.[i * 2 + 1] <- b.[1]
    bytes

/// Wrap raw PCM bytes in a minimal canonical WAV header.
let private buildWav (pcmData: byte[]) (sampleRate: int) : byte[] =
    let channels = 1
    let bitsPerSample = 16
    let byteRate = sampleRate * channels * (bitsPerSample / 8)
    let blockAlign = channels * (bitsPerSample / 8)
    let dataSize = pcmData.Length
    let riffSize = 36 + dataSize

    use ms = new MemoryStream()
    use bw = new BinaryWriter(ms)
    bw.Write(Text.Encoding.ASCII.GetBytes "RIFF")
    bw.Write(riffSize)
    bw.Write(Text.Encoding.ASCII.GetBytes "WAVE")
    bw.Write(Text.Encoding.ASCII.GetBytes "fmt ")
    bw.Write(16)
    bw.Write(1s)                       // PCM
    bw.Write(int16 channels)
    bw.Write(sampleRate)
    bw.Write(byteRate)
    bw.Write(int16 blockAlign)
    bw.Write(int16 bitsPerSample)
    bw.Write(Text.Encoding.ASCII.GetBytes "data")
    bw.Write(dataSize)
    bw.Write(pcmData)
    bw.Flush()
    ms.ToArray()

/// Parse "--name value" style args from argv, with defaults.
let private parseArgs (argv: string[]) =
    let tryGet name =
        argv
        |> Array.tryFindIndex (fun a -> a = name)
        |> Option.bind (fun i -> if i + 1 < argv.Length then Some argv.[i + 1] else None)
    let count = tryGet "--count" |> Option.map int |> Option.defaultValue 1
    let duration = tryGet "--duration" |> Option.map float |> Option.defaultValue 0.9
    let seed = tryGet "--seed" |> Option.map int
    count, duration, seed

/// The actual run logic -- shared by both the fsi-script path (invoked
/// unconditionally below, since FSI does not call [<EntryPoint>]) and a
/// compiled-exe path, if this file is ever fed to `dotnet run` instead.
let private run (argv: string[]) =
    let count, duration, seed = parseArgs argv
    let rng = match seed with Some s -> Random(s) | None -> Random()

    printfn "Ladies and gentlemen, F# presents: %d toot(s)." count

    for n in 0 .. count - 1 do
        let pitch = 95.0 + rng.NextDouble() * 70.0   // 95-165 Hz: baritone to soprano
        let dur = duration * (0.8 + rng.NextDouble() * 0.4)
        let sampleRate = 44100

        let wav =
            synthesize { DurationSeconds = dur; BaseFrequency = pitch; SampleRate = sampleRate } rng
            |> toPcm16
            |> fun pcm -> buildWav pcm sampleRate

        let tempFile = Path.Combine(Path.GetTempPath(), sprintf "fsharp-fart-%s.wav" (Guid.NewGuid().ToString "N"))
        File.WriteAllBytes(tempFile, wav)

        if RuntimeInformation.IsOSPlatform(OSPlatform.Windows) then
            PlaySoundW(tempFile, IntPtr.Zero, SND_FILENAME ||| SND_SYNC) |> ignore
        else
            printfn "(Not Windows -- can't auto-play, but here's your WAV:) %s" tempFile

        (try File.Delete tempFile with _ -> ())

        if count > 1 && n < count - 1 then
            Threading.Thread.Sleep(150 + rng.Next(400))

    printfn "Done. You're welcome, or I'm sorry -- pick one."
    0

// FSI runs a script top-to-bottom and ignores [<EntryPoint>], so invoke
// directly here, using fsi's own view of the command-line arguments
// (fsi.CommandLineArgs.[0] is the script path itself, so skip it).
run (fsi.CommandLineArgs.[1..])
|> ignore
