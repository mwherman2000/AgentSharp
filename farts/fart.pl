#!/usr/bin/env perl
#
# fart.pl - a tiny, dependency-free fart-sound synthesizer in Perl.
#
# Perl is my (Cody Pando's) favorite language for a silly little script like
# this: it ships everywhere, has pack()/unpack() built right into the core
# for exactly this kind of raw-binary wrangling, and nobody expects a fart
# noise generator to be this terse.
#
# No CPAN modules required -- the waveform (buzzy tone + filtered noise +
# an amplitude envelope) is synthesized sample-by-sample, packed into a
# 16-bit PCM mono WAV file by hand, written to a temp file, and played back
# using whatever the host OS has lying around (PowerShell's SoundPlayer on
# Windows, afplay on macOS, aplay/paplay/play on Linux).
#
# Usage:
#   perl fart.pl

use strict;
use warnings;
use File::Temp qw(tempfile);

srand();

my $SAMPLE_RATE = 44100;

sub generate_fart_wav {
    my $duration    = 0.8 + rand(1.6);                 # 0.8s - 2.4s
    my $total       = int($SAMPLE_RATE * $duration);
    my $base_freq   = 55 + rand(70);                    # low buzzy fundamental, 55-125 Hz
    my $vib_rate    = 3 + rand(4);
    my $vib_depth   = 8 + rand(12);
    my $trem_rate1  = 10 + rand(20);
    my $trem_rate2  = 25 + rand(35);
    my $trem_phase1 = rand(2 * 3.14159265358979);
    my $trem_phase2 = rand(2 * 3.14159265358979);
    my $attack      = 0.01 + rand(0.02);
    my $release     = $duration * (0.2 + rand(0.2));

    my $pi = 3.14159265358979;
    my $phase = 0.0;
    my $noise_state = 0.0;
    my $pcm = '';

    for (my $i = 0; $i < $total; $i++) {
        my $t = $i / $SAMPLE_RATE;

        # --- pitch (with vibrato) ---
        my $freq = $base_freq + $vib_depth * sin(2 * $pi * $vib_rate * $t);
        $phase += $freq / $SAMPLE_RATE;
        $phase -= 1.0 if $phase >= 1.0;

        # Naive sawtooth, a little aliasing adds grit (which suits a fart).
        my $saw = 2.0 * ($phase - int($phase + 0.5));
        my $square = $phase < 0.5 ? 1.0 : -1.0;
        my $tone = $saw * 0.7 + $square * 0.3;

        # Filtered white noise for the "wet" texture.
        my $white = rand(2.0) - 1.0;
        $noise_state += ($white - $noise_state) * 0.15;

        my $wave = $tone * 0.75 + $noise_state * 0.4;

        # --- amplitude envelope ---
        my $env;
        if ($t < $attack) {
            $env = $t / $attack;
        } elsif ($t > $duration - $release) {
            $env = ($duration - $t) / $release;
            $env = 0.0 if $env < 0.0;
        } else {
            $env = 1.0;
        }

        my $tremolo = 0.65
            + 0.25 * sin(2 * $pi * $trem_rate1 * $t + $trem_phase1)
            + 0.10 * sin(2 * $pi * $trem_rate2 * $t + $trem_phase2);
        $tremolo = 1.3 if $tremolo > 1.3;
        $tremolo = 0.0 if $tremolo < 0.0;

        my $sample = $wave * $env * $tremolo * 0.8;

        # Soft clip (tanh) to keep things from sounding too harsh.
        my $x = $sample * 1.3;
        my $e2x = exp(2 * $x);
        $sample = ($e2x - 1) / ($e2x + 1);

        my $int_sample = int($sample * 32767 * 0.9);
        $int_sample = 32767 if $int_sample > 32767;
        $int_sample = -32768 if $int_sample < -32768;

        $pcm .= pack('s<', $int_sample);
    }

    return build_wav($pcm);
}

sub build_wav {
    my ($pcm) = @_;
    my $data_size   = length($pcm);
    my $channels    = 1;
    my $bits        = 16;
    my $byte_rate   = $SAMPLE_RATE * $channels * $bits / 8;
    my $block_align = $channels * $bits / 8;

    my $header = 'RIFF' . pack('V', 36 + $data_size) . 'WAVE'
        . 'fmt ' . pack('V', 16)
        . pack('v', 1)            # PCM
        . pack('v', $channels)
        . pack('V', $SAMPLE_RATE)
        . pack('V', $byte_rate)
        . pack('v', $block_align)
        . pack('v', $bits)
        . 'data' . pack('V', $data_size);

    return $header . $pcm;
}

sub play_wav {
    my ($path) = @_;

    if ($^O eq 'MSWin32' || $^O eq 'cygwin' || $^O eq 'msys') {
        my $win_path = $path;
        if ($^O ne 'MSWin32') {
            # Under Cygwin/MSYS perl, tempfile() hands back a POSIX-style
            # path (e.g. /tmp/xyz.wav) that PowerShell can't see directly --
            # translate it to a real Windows path first.
            my $translated = `cygpath -w "$path" 2>/dev/null`;
            chomp $translated;
            $win_path = $translated if length $translated;
        } else {
            $win_path =~ s{^/([A-Za-z])/}{$1:/};   # just in case
        }
        my $ps_cmd = "(New-Object Media.SoundPlayer '$win_path').PlaySync();";
        return 1 if system('powershell', '-NoProfile', '-Command', $ps_cmd) == 0;
    } elsif ($^O eq 'darwin') {
        return 1 if system('afplay', $path) == 0;
    } else {
        for my $player (['paplay'], ['aplay'], ['play']) {
            return 1 if system(@$player, $path) == 0;
        }
    }
    return 0;
}

print "=== fart.pl ===\n";
print "Brace yourself...\n";

my $wav = generate_fart_wav();
my ($fh, $filename) = tempfile(SUFFIX => '.wav');
binmode $fh;
print $fh $wav;
close $fh;

if (play_wav($filename)) {
    print "...done. :)\n";
} else {
    print "Couldn't auto-play -- open $filename manually to hear it.\n";
}
