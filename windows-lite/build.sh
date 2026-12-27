#!/opt/homebrew/bin/bash
set -euo pipefail

if [[ $# -ne 4 ]]; then
  printf 'Usage: bash windows-lite/build.sh DOTNET CSC_DLL NET48_REFERENCE_DIR PRESENTMON_DIR\n' >&2
  exit 2
fi
absolute() {
  if [[ "$1" = /* ]]; then printf '%s\n' "$1"; else printf '%s/%s\n' "$PWD" "$1"; fi
}
dotnet_path=$(absolute "$1")
roslyn_path=$(absolute "$2")
references=$(absolute "$3")
presentmon=$(absolute "$4")
project=$(cd "$(dirname "$0")/.." && pwd)
cd "$project"
version=$(node -p 'require("./package.json").version')
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
work=.tmp/windows-lite-build
mkdir -p "$work"
export DOTNET_CLI_HOME="$PWD/$work"

compiler=("$dotnet_path" "$roslyn_path" -nologo -noconfig -nostdlib -optimize+ -warnaserror+ "-lib:$references"
    -r:mscorlib.dll -r:System.dll -r:System.Core.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll
    -r:System.Xml.dll -r:System.Management.dll -r:System.Runtime.Serialization.dll
    -resource:localization/en.tsv,FrameMeter.en.tsv
    -resource:windows-lite/FrameMeterLite.exe.config,FrameMeter.Runtime.FrameMeterLite.exe.config
    "-resource:$presentmon/PresentMon.exe,FrameMeter.Runtime.PresentMon.exe"
    "-resource:$presentmon/PresentMon-LICENSE.txt,FrameMeter.Runtime.PresentMon-LICENSE.txt")

runtime=$("$dotnet_path" --list-runtimes | awk '$1 == "Microsoft.NETCore.App" { last = $2 } END { print last }')
[[ -n "$runtime" ]]
printf '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"%s"}}}\n' "$runtime" > "$work/DisplayTests.runtimeconfig.json"
"${compiler[@]}" -target:exe -main:DisplayTests "-out:$work/DisplayTests.dll" windows-lite/*.cs windows-lite/Tests/DisplayTests.cs
"$dotnet_path" "$work/DisplayTests.dll"

printf '[assembly: System.Reflection.AssemblyFileVersion("%s.0")]\n[assembly: System.Reflection.AssemblyInformationalVersion("%s")]\n[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]\n' \
    "$version" "$version" > "$work/AssemblyVersion.cs"
"${compiler[@]}" -define:TRACE -target:winexe -platform:x64 \
    -win32manifest:windows-lite/FrameMeter.manifest -win32icon:windows-lite/FrameMeter.ico \
    "-out:$work/FrameMeterLite.exe" windows-lite/*.cs "$work/AssemblyVersion.cs"
output_dir=${FRAME_METER_WINDOWS_OUTPUT_DIR:-out}
mkdir -p "$output_dir"
executable="$output_dir/frame-meter-$version-lite-windows-x64.exe"
cp "$work/FrameMeterLite.exe" "$executable"
file "$executable"
wc -c "$executable"
shasum -a 256 "$executable"
