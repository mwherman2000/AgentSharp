// FartGoApp - a tiny console program that synthesizes and plays a random
// farting sound.
//
// Original request received:
//   "create and run a console app or script that makes a random farting
//   sound. Choose your favorite language. Add comment that includes a copy
//   of the request you received and a 1-2 sentence abstract of your
//   approach to the solution including the language you chose."
//
// Abstract: I chose Go (no fart implementation existed yet in this repo's
// collection of C#/Python/PowerShell/Bash/Perl/Tcl/F#/JS versions, and Go's
// standard library plus a single static binary makes it trivially runnable
// anywhere). The sound is built from scratch, sample by sample, as 16-bit
// PCM: a randomized low-frequency tone with a couple of buzzy harmonics,
// mixed with filtered noise and an uneven attack/decay envelope, written out
// as a real WAV file and then handed to the OS's default player.
package main

import (
	"bytes"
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

func main() {
	rng := rand.New(rand.NewSource(time.Now().UnixNano()))

	fmt.Println("Synthesizing a fart...")
	samples := generateFart(rng)

	path := "fart_go.wav"
	if err := writeWav(path, samples); err != nil {
		fmt.Println("error writing wav:", err)
		os.Exit(1)
	}

	abs, _ := os.Getwd()
	fmt.Printf("Wrote %.2fs of audio to %s/%s\n", float64(len(samples))/sampleRate, abs, path)

	if err := play(path); err != nil {
		fmt.Println("(couldn't auto-play:", err, ")")
	}

	fmt.Println("Done. \U0001F4A8")
}

// generateFart models a fart as one or more short noisy, pitch-wobbling
// bursts: a low fundamental frequency that glides/wobbles, a couple of
// cheap harmonics for buzz, mixed with leaky-integrated noise for "wetness",
// all shaped by a fast-attack/uneven-decay envelope. Several bursts are
// concatenated with tiny randomized gaps so repeated runs sound different
// and more organic than one flat tone.
func generateFart(rng *rand.Rand) []int16 {
	burstCount := 2 + rng.Intn(3) // 2-4 bursts
	var all []float64

	noiseState := 0.0

	for b := 0; b < burstCount; b++ {
		durationSec := 0.18 + rng.Float64()*0.55
		n := int(durationSec * sampleRate)

		startFreq := 70 + rng.Float64()*110 // 70-180 Hz
		endFreq := startFreq * (0.35 + rng.Float64()*0.35)
		wobbleFreq := 5 + rng.Float64()*4

		phase := 0.0
		for i := 0; i < n; i++ {
			t := float64(i) / float64(n) // 0..1 within burst

			freq := startFreq + (endFreq-startFreq)*t
			freq += math.Sin(t*math.Pi*wobbleFreq) * freq * 0.04
			phase += 2 * math.Pi * freq / sampleRate

			// Fundamental + two cheap harmonics for a buzzy, brassy timbre.
			tone := math.Sin(phase) + 0.5*math.Sin(2*phase) + 0.3*math.Sin(3*phase)

			// Leaky-integrated white noise for the "wet" rasp.
			raw := rng.Float64()*2 - 1
			noiseState = noiseState*0.85 + raw*0.15

			// Fast attack, uneven decay with a little resurgence wobble.
			attack := math.Min(1.0, t/0.04)
			decay := math.Pow(1-t, 1.4)
			envelope := attack * decay * (1 + 0.2*math.Sin(2*math.Pi*7*t))

			sample := envelope * (0.72*tone + 0.5*noiseState)
			all = append(all, sample)
		}

		gapSamples := int(sampleRate * (0.02 + rng.Float64()*0.08))
		for i := 0; i < gapSamples; i++ {
			all = append(all, 0.0)
		}
	}

	// Normalize and convert to 16-bit PCM.
	max := 0.0001
	for _, v := range all {
		if math.Abs(v) > max {
			max = math.Abs(v)
		}
	}
	gain := 0.9 / max

	out := make([]int16, len(all))
	for i, v := range all {
		v = v * gain
		if v > 1 {
			v = 1
		} else if v < -1 {
			v = -1
		}
		out[i] = int16(v * math.MaxInt16)
	}
	return out
}

func writeWav(path string, samples []int16) error {
	const bitsPerSample = 16
	const channels = 1
	byteRate := sampleRate * channels * bitsPerSample / 8
	blockAlign := channels * bitsPerSample / 8
	dataSize := len(samples) * 2

	buf := new(bytes.Buffer)
	buf.WriteString("RIFF")
	binary.Write(buf, binary.LittleEndian, int32(36+dataSize))
	buf.WriteString("WAVE")
	buf.WriteString("fmt ")
	binary.Write(buf, binary.LittleEndian, int32(16))
	binary.Write(buf, binary.LittleEndian, int16(1)) // PCM
	binary.Write(buf, binary.LittleEndian, int16(channels))
	binary.Write(buf, binary.LittleEndian, int32(sampleRate))
	binary.Write(buf, binary.LittleEndian, int32(byteRate))
	binary.Write(buf, binary.LittleEndian, int16(blockAlign))
	binary.Write(buf, binary.LittleEndian, int16(bitsPerSample))
	buf.WriteString("data")
	binary.Write(buf, binary.LittleEndian, int32(dataSize))
	for _, s := range samples {
		binary.Write(buf, binary.LittleEndian, s)
	}

	return os.WriteFile(path, buf.Bytes(), 0644)
}

func play(path string) error {
	var cmd *exec.Cmd
	switch runtime.GOOS {
	case "windows":
		cmd = exec.Command("cmd", "/c", "start", "", path)
	case "darwin":
		cmd = exec.Command("afplay", path)
	default:
		cmd = exec.Command("aplay", path)
	}
	return cmd.Start()
}
