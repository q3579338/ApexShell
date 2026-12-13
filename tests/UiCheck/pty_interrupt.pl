use strict;
use warnings;
use POSIX;
use IO::Handle;
# Disposable MSYS PTY. Refuse to use any pre-existing terminal.
my $mode = shift // "interrupt";
alarm 16;
my @before = glob "/dev/pty[0-9]*";
die "Other terminals in use" if @before;
open(my $master, "+<", "/dev/ptmx") or die "ptmx $!";
my @mine = glob "/dev/pty[0-9]*";
die "Not isolated" unless @mine == 1;
my $pid = fork();
die "fork $!" unless defined($pid);
if (!$pid) {
    alarm 12;
    close $master;
    POSIX::setsid() >= 0 or die "setsid $!";
    open(STDIN, "+<", $mine[0]) or die "slave $!";
    open(STDOUT, ">&", \*STDIN) or die "stdout $!";
    STDOUT->autoflush(1);
    if ($mode eq "line") {
        open(STDERR, ">&", \*STDIN) or die "stderr $!";
        $ENV{TERM}="xterm-256color";
        $ENV{INPUTRC}="/dev/null";
        $ENV{HISTFILE}="/dev/null";
        delete @ENV{qw(ENV BASH_ENV)};
        # Read a line using Readline. No input is evaluated or run.
        exec "/usr/bin/bash","--noprofile","--norc","-c",q{
                bind 'set enable-bracketed-paste off'
                IFS= read -e -r -i 'apexsam' -p 'probe>' answer
                if [[ "$answer" == 'apexsample.txt' ]]; then echo LINE_OK; else echo LINE_BAD; fi
        };
        die "exec $!";
    }
    my $term = POSIX::Termios->new;
    $term->getattr(0);
    $term->setlflag(($term->getlflag | ISIG | ICANON) & ~ECHO);
    $term->setcc(VINTR,3);
    $term->setcc(VEOF,4);
    $term->setcc(VKILL,21);
    $term->setcc(VSUSP,26);
    $term->setattr(0,TCSANOW);
    $SIG{INT} = sub { print "foreground-interrupted\n"; exit 0; };
    $SIG{INT} = "IGNORE" if $mode eq "ignore";
    $SIG{TSTP} = sub { print "foreground-suspend\n"; exit 0; };
    print "new-password-probe\n";
    my $line = <STDIN>;
    if (($mode eq "ignore" || $mode eq "eof") && !defined $line) { print "foreground-eof\n"; exit 0; }
    exit 4;
}
if ($mode eq "line") {
    my $buf="";
    sub read_until {
        my ($pattern)=@_;
        while ($buf !~ $pattern) {
            my $n = sysread($master,my $part,1024);
            die "pty closed" unless $n;
            $buf .= $part;
        }
    }
    read_until(qr/probe>apexsam/);
    print "ready\n"; STDOUT->flush();
    my $keys;
    sysread(STDIN,$keys,12)==12 or die "missing keys";
    syswrite($master,$keys,length $keys);
    read_until(qr/LINE_(?:OK|BAD)/);
    waitpid($pid,0);
    die "Readline mismatch" unless $buf =~ /LINE_OK/;
    print "passed\n"; exit 0;
}
my $buf="";
sysread($master,$buf,256);
die "no prompt" unless $buf =~ /new-password-probe/;
print "ready\n"; STDOUT->flush();
my $char;
sysread(STDIN, $char, 1) == 1 or die "missing input";
syswrite($master,$char,1);
if ($mode eq "ignore") {
    select(undef,undef,undef,0.1);
    die "unexpected exit" unless waitpid($pid,WNOHANG)==0;
    print "still-reading\n"; STDOUT->flush();
    syswrite($master,"abc",3);
    sysread(STDIN,$char,2)==2 or die "missing kill/EOF";
    syswrite($master,$char,2);
    $mode="eof";
}
sysread($master,$buf,256);
waitpid($pid,0);
my $expected = $mode eq "interrupt" ? "interrupted" : $mode;
die "wrong PTY response $?" unless $?==0 && $buf =~ /foreground-$expected/;
print "passed\n";
