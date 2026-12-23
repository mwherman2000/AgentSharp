#!/usr/bin/env tclsh
# ================================================================
#  fart.tcl -- a farting sound, synthesized from scratch, in Tcl.
#
#  Tcl is my (Lucy Pando's) pick for this corner of the repo's fart
#  museum (C#, PowerShell x2, Python, Perl, F#, JavaScript...) --
#  it's the one language here that nobody had gotten to yet, it
#  ships on this box already (tclsh, no install), and `binary
#  format`/`binary scan` give you exact-width, exact-endianness
#  byte packing as a built-in primitive -- which is all a hand-
#  rolled WAV file header and 16-bit PCM payload really need. No
#  packages, no "use" statements, nothing to require.
#
#  Synthesis approach (44.1kHz, 16-bit mono PCM, built by hand into
#  a WAV, same recipe as its siblings in this folder):
#    - Several "toots" are generated back-to-back, each with its own
#      duration, pitch and noisiness, separated by short silent gaps.
#    - Each toot layers a few harmonics of a buzzy tone with a
#      drooping, wobbling pitch (vibrato) and a leaky-integrator
#      ("brown") noise component for the wet rasp, shaped by a fast
#      attack / slow release envelope plus a tremolo wobble so the
#      volume sputters instead of droning.
#
#  Usage:
#      tclsh fart.tcl
#      tclsh fart.tcl --save out.wav
#      tclsh fart.tcl --save out.wav --no-play
#      tclsh fart.tcl --seed 42
# ================================================================

set PI 3.14159265358979
set SAMPLE_RATE 44100

# ---- tiny seedable PRNG (so --seed gives reproducible output; Tcl's
# built-in `rand()` only reseeds via srand, which is good enough here) ----
proc rnd {} {
    return [expr {rand()}]
}

proc rndRange {lo hi} {
    return [expr {$lo + rand() * ($hi - $lo)}]
}

proc rndInt {lo hi} {
    return [expr {int($lo + rand() * ($hi - $lo + 1))}]
}

# Generate one "toot" as a list of floats in roughly [-1, 1].
proc generatePulse {duration baseFreq wobble noiseMix} {
    global PI SAMPLE_RATE
    set n [expr {int($SAMPLE_RATE * $duration)}]

    # Brown-ish noise: integrate white noise, leak it, then normalize.
    set noise [list]
    set acc 0.0
    set peak 1e-9
    for {set i 0} {$i < $n} {incr i} {
        set acc [expr {($acc + (rand()*2.0-1.0)) * 0.98}]
        lappend noise $acc
        set a [expr {abs($acc)}]
        if {$a > $peak} { set peak $a }
    }
    set normNoise [list]
    foreach v $noise { lappend normNoise [expr {$v / $peak}] }

    set samples [list]
    set phase 0.0
    for {set i 0} {$i < $n} {incr i} {
        set t [expr {double($i) / $SAMPLE_RATE}]
        set progress [expr {double($i) / $n}]

        # Pitch droops over the toot, with a vibrato wobble layered on top.
        set pitchDrop [expr {1.0 - 0.55 * $progress}]
        set vibrato [expr {1.0 + $wobble * sin(2*$PI*14*$t) * (1 - $progress*0.5)}]
        set freq [expr {$baseFreq * $pitchDrop * $vibrato}]

        set phase [expr {$phase + $freq / $SAMPLE_RATE}]
        set phase [expr {$phase - floor($phase)}]

        # A few harmonics of a buzzy tone -- the "raspberry" timbre.
        set tone [expr {
            1.0  * sin(2*$PI*1*$phase) +
            0.5  * sin(2*$PI*2*$phase) +
            0.3  * sin(2*$PI*3*$phase) +
            0.15 * sin(2*$PI*4*$phase)
        }]
        set tone [expr {$tone / 1.95}]

        # Fast attack, tremolo sustain, decay to silence.
        set attack [expr {min(1.0, $i / (0.02*$SAMPLE_RATE + 1))}]
        set release [expr {min(1.0, ($n - $i) / (0.08*$SAMPLE_RATE + 1))}]
        set tremolo [expr {1.0 + 0.25 * sin(2*$PI*30*$t)}]
        set envelope [expr {$attack * $release * $tremolo}]

        set noiseVal [lindex $normNoise $i]
        set mixed [expr {(1-$noiseMix)*$tone + $noiseMix*$noiseVal}]
        set s [expr {$mixed * $envelope}]
        if {$s > 1.0} { set s 1.0 }
        if {$s < -1.0} { set s -1.0 }
        lappend samples $s
    }
    return $samples
}

# Tcl's expr doesn't have min()/max() before 8.5 math funcs, but 8.6 does.
# (Verified present on this interpreter; if not, define fallbacks.)
if {[catch {expr {min(1,2)}}]} {
    proc tcl::mathfunc::min {a b} { if {$a < $b} { return $a } else { return $b } }
    proc tcl::mathfunc::max {a b} { if {$a > $b} { return $a } else { return $b } }
}

proc makeFart {} {
    set numPulses [rndInt 2 4]
    set all [list]
    for {set i 0} {$i < $numPulses} {incr i} {
        set duration [rndRange 0.25 0.9]
        set baseFreq [rndRange 70 160]
        set wobble [rndRange 0.05 0.25]
        set noiseMix [rndRange 0.25 0.45]
        set all [concat $all [generatePulse $duration $baseFreq $wobble $noiseMix]]
        if {$i < $numPulses - 1} {
            set gap [expr {int($::SAMPLE_RATE * [rndRange 0.05 0.3])}]
            for {set g 0} {$g < $gap} {incr g} { lappend all 0.0 }
        }
    }
    return $all
}

proc writeWav {path samples} {
    global SAMPLE_RATE
    set pcm ""
    foreach s $samples {
        if {$s > 1.0} { set s 1.0 }
        if {$s < -1.0} { set s -1.0 }
        set v [expr {int($s * 32767)}]
        append pcm [binary format s1 $v]
    }
    set dataSize [string length $pcm]
    set channels 1
    set bits 16
    set byteRate [expr {$SAMPLE_RATE * $channels * $bits / 8}]
    set blockAlign [expr {$channels * $bits / 8}]

    set header [binary format a4i1a4 "RIFF" [expr {36 + $dataSize}] "WAVE"]
    append header [binary format a4i1 "fmt " 16]
    append header [binary format s1s1i1i1s1s1 1 $channels $SAMPLE_RATE $byteRate $blockAlign $bits
    ]
    append header [binary format a4i1 "data" $dataSize]

    set fh [open $path wb]
    fconfigure $fh -translation binary
    puts -nonewline $fh $header
    puts -nonewline $fh $pcm
    close $fh
}

proc playWav {path} {
    global tcl_platform
    if {$tcl_platform(platform) eq "windows"} {
        set winPath [file nativename [file normalize $path]]
        set psCmd "(New-Object Media.SoundPlayer '$winPath').PlaySync();"
        catch {exec powershell -NoProfile -Command $psCmd} err
        return
    }
    switch -- $tcl_platform(os) {
        "Darwin" { catch {exec afplay $path} }
        default {
            if {[catch {exec aplay $path}]} {
                if {[catch {exec paplay $path}]} {
                    catch {exec play $path}
                }
            }
        }
    }
}

# ---- argument parsing ----
set savePath ""
set noPlay 0
set seed [clock microseconds]

for {set ai 0} {$ai < $argc} {incr ai} {
    set a [lindex $argv $ai]
    switch -- $a {
        "--save" { incr ai; set savePath [lindex $argv $ai] }
        "--no-play" { set noPlay 1 }
        "--seed" { incr ai; set seed [lindex $argv $ai] }
        default { puts "Unknown argument: $a" }
    }
}

expr srand($seed)

puts "=== fart.tcl ==="
puts "Brace yourself..."

set samples [makeFart]

if {$savePath ne ""} {
    writeWav $savePath $samples
    puts "Saved fart to $savePath"
    set outPath $savePath
} else {
    set outPath [file join [file dirname [file normalize [info script]]] [format "tclfart_%d.wav" [clock microseconds]]]
    writeWav $outPath $samples
}

if {!$noPlay} {
    puts "PFFFFFFFFT..."
    playWav $outPath
    puts "...done. (pbbbbbt)"
}

if {$savePath eq ""} {
    catch {file delete $outPath}
}
