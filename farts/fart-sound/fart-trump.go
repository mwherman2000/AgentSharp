// fart-trump.go — Donald J. Pando's entry in the house fart-sound collection.
// Built in Go, which, believe me, compiles faster than any other language,
// and the binary it produces is tremendous, really tremendous, nobody's
// ever seen a binary like it.
//
// No external packages. No dependencies, folks — we build EVERYTHING
// ourselves, right here, at home, in America (well, in this directory).
// A 16-bit PCM mono WAV is synthesized sample-by-sample: a low,
// descending "honk" tone, buzzy harmonics for texture, and filtered
// noise for the wet rasp, all wrapped in an envelope with multiple
// pulses — because one pulse is for losers, we do THREE.
//
// Usage:
//
//	go run fart-trump.go
//	go run fart-trump.go -save out.wav
//	go run fart-trump.go -save out.wav -no-play
//	go run fart-trump.go -seed 45
package main

import (
	"bufio"
	"encoding/binary"
	"flag"
	"fmt"
	"math"
	"math/rand"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
)

const sampleRate = 44100

type pulse struct {
	start, length, amp float64
}

func envelope(tNorm float64, pulses []pulse) float64 {
	total := 0.0
	for _, p := range pulses {
		d := (tNorm - p.start) / p.length
		total += p.amp * math.Exp(-d*d)
	}
	if total > 1.0 {
		total = 1.0
	}
	return total
}

func softClip(x, drive float64) float64 {
	return math.Tanh(x * drive)
}

// synthesize builds the greatest, most tremendous fart waveform ever
// constructed by human or machine, as a slice of floats in [-1, 1].
func synthesize(rng *rand.Rand, duration float64) []float64 {
	n := int(sampleRate * duration)
	samples := make([]float64, n)

	numPulses := 3 + rng.Intn(3) // 3..5 — always winning, never just one
	pulses := make([]pulse, numPulses)
	for i := 0; i < numPulses; i++ {
		center := (float64(i) + 0.1 + rng.Float64()*0.8) / float64(numPulses)
		if center > 1.0 {
			center = 1.0
		}
		pulses[i] = pulse{
			start:  center,
			length: 0.03 + rng.Float64()*0.06,
			amp:    0.55 + rng.Float64()*0.45,
		}
	}

	freqStart := 150.0 + rng.Float64()*30 // starts high and strong, like the economy
	freqEnd := 55.0 + rng.Float64()*25    // ends low, like the fake-news ratings

	phase := 0.0
	noiseState := 0.0
	noiseAlpha := 0.1

	for i := 0; i < n; i++ {
		t := float64(i) / sampleRate
		tNorm := t / duration

		env := envelope(tNorm, pulses)

		freq := freqStart + (freqEnd-freqStart)*tNorm
		freq += 9.0 * math.Sin(2*math.Pi*11.0*t) // vibrato — total winning wobble

		phase += 2 * math.Pi * freq / sampleRate
		for phase > 2*math.Pi {
			phase -= 2 * math.Pi
		}
		// sawtooth carrier, buzzier than a plain sine — nobody likes a plain sine
		saw := (phase / math.Pi) - 1.0

		white := rng.Float64()*2 - 1
		noiseState += noiseAlpha * (white - noiseState)
		noise := noiseState * 2.0

		mixed := env * (0.65*saw + 0.45*noise)
		samples[i] = softClip(mixed, 2.0)
	}

	return samples
}

func writeWav(path string, samples []float64) error {
	f, err := os.Create(path)
	if err != nil {
		return err
	}
	defer f.Close()
	w := bufio.NewWriter(f)
	defer w.Flush()

	dataBytes := len(samples) * 2
	byteRate := sampleRate * 2
	riffSize := 36 + dataBytes

	write := func(v interface{}) { binary.Write(w, binary.LittleEndian, v) }

	w.WriteString("RIFF")
	write(int32(riffSize))
	w.WriteString("WAVE")
	w.WriteString("fmt ")
	write(int32(16))
	write(int16(1)) // PCM — real, honest encoding, no fake news
	write(int16(1)) // mono
	write(int32(sampleRate))
	write(int32(byteRate))
	write(int16(2))  // block align
	write(int16(16)) // bits per sample
	w.WriteString("data")
	write(int32(dataBytes))

	for _, s := range samples {
		if s > 1.0 {
			s = 1.0
		}
		if s < -1.0 {
			s = -1.0
		}
		write(int16(s * 32000))
	}
	return nil
}

func play(path string) error {
	switch runtime.GOOS {
	case "windows":
		abs, _ := filepath.Abs(path)
		psCmd := fmt.Sprintf("(New-Object Media.SoundPlayer '%s').PlaySync();", abs)
		cmd := exec.Command("powershell", "-NoProfile", "-Command", psCmd)
		return cmd.Run()
	case "darwin":
		return exec.Command("afplay", path).Run()
	default:
		if err := exec.Command("aplay", path).Run(); err == nil {
			return nil
		}
		return exec.Command("paplay", path).Run()
	}
}

func main() {
	savePath := flag.String("save", "", "output WAV path (default: temp file, deleted after playing)")
	noPlay := flag.Bool("no-play", false, "don't play the sound, just synthesize it")
	seed := flag.Int64("seed", 0, "random seed (0 = time-based, a fresh tremendous fart every run)")
	duration := flag.Float64("duration", 1.6, "duration in seconds")
	flag.Parse()

	var rng *rand.Rand
	if *seed == 0 {
		rng = rand.New(rand.NewSource(rand.Int63()))
	} else {
		rng = rand.New(rand.NewSource(*seed))
	}

	fmt.Println("Ladies and gentlemen... presenting... THE BIGGEST, LOUDEST fart ever compiled. Nobody compiles like Go. Tremendous.")

	samples := synthesize(rng, *duration)

	out := *savePath
	cleanup := false
	if out == "" {
		f, err := os.CreateTemp("", "fart-trump-*.wav")
		if err != nil {
			fmt.Fprintln(os.Stderr, "could not create temp file:", err)
			os.Exit(1)
		}
		out = f.Name()
		f.Close()
		cleanup = true
	}

	if err := writeWav(out, samples); err != nil {
		fmt.Fprintln(os.Stderr, "failed to write WAV:", err)
		os.Exit(1)
	}
	fmt.Printf("Wrote %d samples (%.2fs) to %s\n", len(samples), *duration, out)

	if !*noPlay {
		if err := play(out); err != nil {
			fmt.Fprintln(os.Stderr, "Couldn't play audio (failing media's fault, not ours):", err)
		} else {
			fmt.Println("TREMENDOUS. A 10 out of 10 fart. Total victory.")
		}
	}

	if cleanup && *savePath == "" {
		os.Remove(out)
	}
}
