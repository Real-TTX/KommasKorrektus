#!/usr/bin/perl
# Gives a 64-bit Mach-O program a UUID of its own (LC_UUID), made from a name: the same name always gives the same UUID.
#
#   perl scripts/macho-uuid.pl <program> <name>
#
# Every .NET program starts from the same apphost, so all of them carry its UUID. macOS' Local Network privacy finds the app of a blocked access
# by that UUID and takes one of our apps for another: it never asks for the right one and never lists it (Apple TN3179, build-time considerations).
# Run it before codesign: the signature covers the UUID.
use strict;
use warnings;
use Digest::SHA qw(sha256);

my ($file, $name) = @ARGV;
die "usage: macho-uuid.pl <program> <name>\n" unless defined $name && length $name;

open(my $program, '+<:raw', $file) or die "$file: $!\n";
read($program, my $header, 32) == 32 or die "$file: too short\n";
my ($magic, undef, undef, undef, $commands) = unpack('V5', $header);
$magic == 0xFEEDFACF or die "$file: not a 64-bit Mach-O program\n";

my $offset = 32;
for (1 .. $commands) {
    seek($program, $offset, 0);
    read($program, my $command, 8) == 8 or die "$file: load commands cut off\n";
    my ($kind, $size) = unpack('V2', $command);
    if ($kind == 0x1B) { # LC_UUID
        my @uuid = unpack('C16', substr(sha256($name), 0, 16));
        $uuid[6] = ($uuid[6] & 0x0F) | 0x80; # version 8: made by our own rule
        $uuid[8] = ($uuid[8] & 0x3F) | 0x80;
        seek($program, $offset + 8, 0);
        print {$program} pack('C16', @uuid);
        close($program) or die "$file: $!\n";
        exit 0;
    }

    $offset += $size;
}

die "$file: no LC_UUID\n";
