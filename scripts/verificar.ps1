$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

dotnet test tests\Sonr.Tests\Sonr.Tests.csproj -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Las pruebas no terminaron correctamente.' }

Copy-Item -Path 'src\Sonr.App\worker\*.py' -Destination 'worker' -Force
$bundleDirectory = 'artefactos'
$bundle = Join-Path $bundleDirectory 'recursos_portables.zip'
New-Item -ItemType Directory -Force -Path $bundleDirectory | Out-Null
$sourceLatest = (Get-ChildItem runtime,modelos\whisper,herramientas,worker -Recurse -File |
    Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).LastWriteTimeUtc
if (-not (Test-Path -LiteralPath $bundle) -or
    (Get-Item -LiteralPath $bundle).LastWriteTimeUtc -lt $sourceLatest) {
    Write-Host 'Empaquetando motor de transcripción, llama.cpp, Python y FFmpeg…'
    if (Test-Path -LiteralPath $bundle) {
        $previousBundle = Join-Path $env:TEMP ('sonr-bundle-anterior-' + [Guid]::NewGuid().ToString('N') + '.zip')
        Move-Item -LiteralPath $bundle -Destination $previousBundle
    }
    tar.exe --options zip:compression=store -a -cf $bundle runtime herramientas worker
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo crear el paquete portable.' }
}

$publishTemp = Join-Path $env:TEMP ('sonr-stub-' + [Guid]::NewGuid().ToString('N'))
dotnet publish src\Sonr.App\Sonr.App.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
    -o $publishTemp --nologo
if ($LASTEXITCODE -ne 0) { throw 'La publicación no terminó correctamente.' }

Copy-Item -LiteralPath (Join-Path $publishTemp 'sonr.exe') -Destination 'aplicacion_exe\sonr.exe' -Force

# El recurso administrado de .NET no admite más de 2 GB. El archivo portable usa
# un sobre autocontenido: host .NET + ZIP + SHA-256 + longitud + marca.
$bundleHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $bundle).Hash
$bundleLength = (Get-Item -LiteralPath $bundle).Length
$output = [System.IO.File]::Open(
    (Join-Path $root 'aplicacion_exe\sonr.exe'),
    [System.IO.FileMode]::Append,
    [System.IO.FileAccess]::Write,
    [System.IO.FileShare]::None)
$input = [System.IO.File]::OpenRead((Join-Path $root $bundle))
try {
    $input.CopyTo($output, 1048576)
    $hashBytes = New-Object byte[] 32
    for ($i = 0; $i -lt 32; $i++) {
        $hashBytes[$i] = [Convert]::ToByte($bundleHash.Substring($i * 2, 2), 16)
    }
    $output.Write($hashBytes, 0, $hashBytes.Length)
    $lengthBytes = [BitConverter]::GetBytes([Int64]$bundleLength)
    $output.Write($lengthBytes, 0, $lengthBytes.Length)
    $magic = [Text.Encoding]::ASCII.GetBytes('SONR_PORTABLE_01')
    $output.Write($magic, 0, $magic.Length)
    $output.Flush($true)
} finally {
    $input.Dispose()
    $output.Dispose()
}

$delivered = @(Get-ChildItem -LiteralPath 'aplicacion_exe' -Force)
if ($delivered.Count -ne 1 -or $delivered[0].Name -ne 'sonr.exe') {
    throw 'aplicacion_exe debe contener exclusivamente sonr.exe.'
}
if ($delivered[0].Length -le $bundleLength) { throw 'El ejecutable no contiene el paquete portable.' }

$required = @(
    'aplicacion_exe\sonr.exe',
    'worker\transcribir.py',
    'herramientas\ffmpeg.exe',
    'herramientas\ffprobe.exe',
    'herramientas\llama\llama-server.exe',
    'runtime\python\python.exe'
)
foreach ($file in $required) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Falta el componente portable: $file" }
}

Add-Type -AssemblyName System.Drawing
$icon = [System.Drawing.Icon]::ExtractAssociatedIcon((Resolve-Path 'aplicacion_exe\sonr.exe'))
if ($null -eq $icon -or $icon.Width -lt 16) { throw 'El ejecutable no contiene el icono de Sonr.' }
$bitmap = $icon.ToBitmap()
if ($bitmap.GetPixel(0, 0).A -eq 0 -and $bitmap.GetPixel([int]($bitmap.Width / 2), [int]($bitmap.Height / 2)).A -eq 0) {
    throw 'El icono extraído está vacío.'
}
$bitmap.Dispose()
$icon.Dispose()

$networking = Select-String -Pattern 'HttpClient|WebClient|TcpClient|UdpClient|Socket' -Path 'src\Sonr.App\*.cs','src\Sonr.Core\*.cs','worker\*.py' -List 2>$null | Where-Object { $_.Filename -notlike '*LocalLlmAnalyzer.cs' -and $_.Filename -notlike '*PortableResources.cs' }
if ($networking) { throw "Se encontró código de red no permitido: $networking" }
if (-not (Select-String -LiteralPath 'src\Sonr.Core\LocalLlmAnalyzer.cs' -Pattern '127\.0\.0\.1' -Quiet)) {
    throw 'El único cliente HTTP permitido debe estar limitado a 127.0.0.1.'
}
$parakeet = Get-ChildItem modelos,worker,runtime -Recurse -ErrorAction SilentlyContinue |
    Where-Object Name -match 'parakeet|sherpa'
if ($parakeet) { throw 'Parakeet o Sherpa-ONNX siguen presentes en los recursos portables.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$bundleZip = [System.IO.Compression.ZipFile]::OpenRead((Join-Path $root $bundle))
try {
    $bundledGguf = @($bundleZip.Entries | Where-Object { $_.FullName -match '\.gguf$' })
} finally {
    $bundleZip.Dispose()
}
if ($bundledGguf.Count -gt 0) { throw 'El portable no debe incluir modelos GGUF de lenguaje.' }

Write-Host 'Verificación completa: pruebas, publicación autocontenida, integrantes internos e icono.'
