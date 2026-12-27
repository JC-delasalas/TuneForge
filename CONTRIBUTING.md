# Contributing

Bug reports and ideas are welcome as issues. Leave out serial numbers and personal folder names.

To change the code, fork the repository and open a pull request. Nobody but the owner can push here, and
nothing is merged until the owner has approved it.

- `.\build.ps1` builds everything and runs the tests, with tools that come with Windows. The code is C# 5.
- No bundled programs, drivers or libraries. That is a promise the readme makes.
- Code that deletes or changes something needs a test and must be able to refuse unsafe paths.
- Your contribution is given under the project's licence, GPL-3.0.
