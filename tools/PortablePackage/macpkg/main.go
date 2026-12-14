// Package main builds the Apple receipt from the exact POSIX stream that goes
// into the installer. Never materialize the framework symlinks on Windows.
package main

import (
	"bufio"
	"errors"
	"fmt"
	"io"
	"os"
	"time"

	"github.com/deploymenttheory/go-macos-pkg/pkg/bom"
	"github.com/deploymenttheory/go-macos-pkg/pkg/cpio"
	"github.com/deploymenttheory/go-macos-pkg/pkg/xar"
)

func receipt(r io.Reader, w io.Writer) error {
	reader := cpio.NewReader(bufio.NewReader(r))
	builder := bom.NewBuilder()
	for {
		h, err := reader.Next()
		if errors.Is(err, io.EOF) {
			break
		}
		if err != nil {
			return err
		}
		item := bom.Entry{Path: h.Name, Mode: uint16(h.Mode), UID: h.UID, GID: h.GID, Architecture: 15,
			ModTime: h.ModTime, Size: h.Size}
		switch h.Mode & cpio.ModeTypeMask {
		case cpio.ModeDir:
			item.Type = bom.TypeDirectory
		case cpio.ModeSymlink:
			target, err := io.ReadAll(reader)
			if err != nil {
				return err
			}
			item.Type, item.LinkTarget, item.Checksum = bom.TypeLink, string(target), bom.CksumBytes(target)
		default:
			hash := bom.NewCksum()
			n, err := io.Copy(hash, reader)
			if err != nil {
				return err
			}
			if n != h.Size {
				return io.ErrUnexpectedEOF
			}
			item.Type, item.Checksum = bom.TypeFile, hash.Sum32()
		}
		if err := builder.Add(item); err != nil {
			return err
		}
	}
	return builder.Build(w)
}

func archive(w io.Writer) error {
	x, err := xar.NewWriter(w, xar.WriterOptions{CreationTime: time.Unix(315532800, 0).UTC(), TempDir: "."})
	if err != nil {
		return err
	}
	dir := xar.FileHeader{Mode: 0755, User: "root", Group: "wheel"}
	if err = x.AddDir("ApexShell.pkg", dir); err != nil {
		return err
	}
	for _, path := range []string{"Distribution", "ApexShell.pkg/PackageInfo", "ApexShell.pkg/Bom", "ApexShell.pkg/Payload"} {
		f, err := os.Open(path)
		if err != nil {
			return err
		}
		hdr := xar.FileHeader{Mode: 0644, User: "root", Group: "wheel"}
		err = x.AddFile(path, hdr, xar.EncodingNone, f)
		f.Close()
		if err != nil {
			return err
		}
	}
	return x.Close()
}

func main() {
	var err error
	switch os.Args[1] {
	case "bom":
		err = receipt(os.Stdin, os.Stdout)
	case "xar":
		err = archive(os.Stdout)
	default:
		err = errors.New("expected bom or xar")
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
