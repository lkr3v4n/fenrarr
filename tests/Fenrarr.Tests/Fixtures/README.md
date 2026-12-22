# Test fixtures

- `Rar/Rar*.rar`, `Rar/Rar2.multi.r*`: unmodified files from the SharpCompress test suite, tag 0.50.12, under the MIT
  licence in `Rar/SHARPCOMPRESS-LICENSE.txt`. Password: `test`.
- `Zip/*.zip`: made with 7-Zip for this project. Password: `test`.
- Traversal and RAR4 symlink archives are made during the tests by `RarPatcher`, which edits one header of a real RAR.

## Still to be provided

`Rar/symlink.rar` and `Rar/hardlink.rar`, made on Linux with RARLAB `rar` 5.5 or later. The two `Rar_link_is_rejected`
tests fail until these exist.

    echo hello > target.txt
    ln -s target.txt link.txt
    rar a -ol symlink.rar target.txt link.txt
    ln target.txt hard.txt
    rar a -oh hardlink.rar target.txt hard.txt
