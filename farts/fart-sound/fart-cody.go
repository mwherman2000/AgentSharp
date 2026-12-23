// fart-cody.go - Cody Pando's fifth entry in the house fart-sound collection
// (after fart-cody.py, fart-cody.rs, fart-cody.js, fart-cody.c).
//
// Standard library only: math, math/rand and encoding/binary are enough to
// synthesize a waveform and hand-roll a WAV file - no third-party packages.
//
// Where the earlier entries went with chained toots (Python), a pitch-bent
// "brraaap" with popcorn crackle (Rust), a detuned beating-oscillator squelch
// (JS) and a double-barrel pop+rumble (C), this one runs a buzzy sawtooth
// through a resonant low-pass filter whose cutoff sweeps downward over the
// note - the classic analog-synth "wah" - sprinkled with crackle pops, and
// closed off with one short rising toot, like a surprised afterthought.
//
// Build:
//
//	go build -o fart-cody-go.exe fart-cody.go
//
// Run:
//
//	fart-cody-go.exe                  synthesizes, writes fart-cody-go.wav, plays it
//	fart-cody-go.exe --no-play        just writes the WAV
//	fart-cody-go.exe --save out.wav   choose the output path
package main

import (
	"encoding/binary"
	"fmt"
	"math"
	"math/rand"
	"os"
	"os/exec"
	"runtime"
	"time"
)

const sampleRate = 44100

// svfLowpass is a simple resonant state-variable low-pass filter: cheap,
// stable, and gives that classic "squelchy wah" character as cutoff moves.
type svfLowpass struct {
	low, band float64
}

func (f *svfLowpass) step(input, cutoff, resonance float64) float64 {
	// cutoff and resonance both expected roughly in (0, 1).
	f.low += cutoff * f.band
	high := input - f.low - resonance*f.band
	f.band += cutoff * high
	return f.low
}

func synthesizeFart(rng *rand.Rand) []float64 {
	durationSec := 1.1 + rng.Float64()*0.5
	n := int(sampleRate * durationSec)
	samples := make([]float64, n)

	baseFreq := 95.0 + rng.Float64()*40.0 // buzzy fundamental
	phase := 0.0
	filt := svfLowpass{}

	// A handful of crackle pops scattered through the body.
	popCount := 4 + rng.Intn(5)
	popTimes := make([]float64, popCount)
	for i := range popTimes {
		popTimes[i] = rng.Float64() * durationSec * 0.85
	}

	for i := 0; i < n; i++ {
		t := float64(i) / sampleRate
		progress := t / durationSec

		// Pitch wavers a bit so the buzz doesn't sound like a dead tone.
		freq := baseFreq + 10*math.Sin(2*math.Pi*6.5*t) + (rng.Float64()*2 - 1)
		phase += freq / sampleRate
		phase -= math.Floor(phase)
		saw := 2*phase - 1 // sawtooth: rich harmonics for the filter to chew on

		// Cutoff sweeps from open to closed over the note - the "wah".
		cutoff := 0.45*math.Exp(-2.2*progress) + 0.02
		resonance := 0.18
		filtered := filt.step(saw, cutoff, resonance)

		// Crackle: brief sharp impulses layered on top.
		crackle := 0.0
		for _, pt := range popTimes {
			dt := t - pt
			if dt >= 0 && dt < 0.006 {
				crackle += (1 - dt/0.006) * (rng.Float64()*2 - 1)
			}
		}

		envelope := math.Min(1.0, t/0.02) * math.Pow(1-progress, 1.1)
		samples[i] = (filtered*0.85 + crackle*0.5) * envelope
	}

	// A short rising "toot" tacked on at the end, like an afterthought.
	tootDur := 0.18
	tootN := int(sampleRate * tootDur)
	tootStart := len(samples)
	samples = append(samples, make([]float64, tootN)...)
	tootPhase := 0.0
	for i := 0; i < tootN; i++ {
		t := float64(i) / sampleRate
		progress := t / tootDur
		freq := 180 + 220*progress
		tootPhase += freq / sampleRate
		tootPhase -= math.Floor(tootPhase)
		tone := 2*tootPhase - 1
		envelope := math.Sin(math.Pi*progress) * 0.6
		samples[tootStart+i] = tone * envelope
	}

	// Normalize to avoid clipping.
	peak := 1e-9
	for _, s := range samples {
		if a := math.Abs(s); a > peak {
			peak = a
		}
	}
	for i := range samples {
		samples[i] = (samples[i] / peak) * 0.9
	}

	return samples
}

func writeWav(path string, samples []float64) error {
	f, err := os.Create(path)
	if err != nil {
		return err
	}
	defer f.Close()

	dataSize := uint32(len(samples) * 2)
	byteRate := uint32(sampleRate * 2)

	write := func(b []byte) { f.Write(b) }
	u32 := func(v uint32) []byte {
		b := make([]byte, 4)
		binary.LittleEndian.PutUint32(b, v)
		return b
	}
	u16 := func(v uint16) []byte {
		b := make([]byte, 2)
		binary.LittleEndian.PutUint16(b, v)
		return b
	}

	write([]byte("RIFF"))
	write(u32(36 + dataSize))
	write([]byte("WAVE"))

	write([]byte("fmt "))
	write(u32(16))
	write(u16(1)) // PCM
	write(u16(1)) // mono
	write(u32(sampleRate))
	write(u32(byteRate))
	write(u16(2))  // block align
	write(u16(16)) // bits per sample

	write([]byte("data"))
	write(u32(dataSize))

	for _, s := range samples {
		if s > 1 {
			s = 1
		}
		if s < -1 {
			s = -1
		}
		binary.Write(f, binary.LittleEndian, int16(s*32767))
	}

	return nil
}

func playWav(path string) error {
	switch runtime.GOOS {
	case "windows":
		ps := fmt.Sprintf("(New-Object Media.SoundPlayer '%s').PlaySync();", path)
		return exec.Command("powershell", "-NoProfile", "-Command", ps).Run()
	default:
		for _, player := range []string{"afplay", "aplay", "paplay"} {
			cmd := exec.Command(player, path)
			if err := cmd.Run(); err == nil {
				return nil
			}
		}
		return fmt.Errorf("no audio player found")
	}
}

func main() {
	noPlay := false
	savePath := "fart-cody-go.wav"
	args := os.Args[1:]
	for i := 0; i < len(args); i++ {
		switch args[i] {
		case "--no-play":
			noPlay = true
		case "--save":
			if i+1 < len(args) {
				savePath = args[i+1]
				i++
			}
		}
	}

	rng := rand.New(rand.NewSource(time.Now().UnixNano()))

	fmt.Println("Synthesizing a resonant wah-squelch in Go...")
	samples := synthesizeFart(rng)

	if err := writeWav(savePath, samples); err != nil {
		fmt.Fprintf(os.Stderr, "Failed to write %s: %v\n", savePath, err)
		os.Exit(1)
	}
	fmt.Printf("Wrote %s\n", savePath)

	if !noPlay {
		if err := playWav(savePath); err != nil {
			fmt.Printf("Could not auto-play audio here; open %s manually.\n", savePath)
		}
	}
}
