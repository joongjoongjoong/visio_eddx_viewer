<#
.SYNOPSIS
    지정한 입력 경로(폴더 또는 단일 .eddx 파일)에서 텍스트·썸네일·메타데이터·내장 미디어를 익명화하여
    출력 폴더에 안전한 복제본(sample_01.eddx, ...)을 생성합니다.
    원본 .eddx 파일은 절대 수정하지 않습니다.

.NOTES
    - Windows PowerShell 5.1 호환
    - XML 네임스페이스 유무와 무관하게 LocalName 기준으로 모든 텍스트/메타데이터 요소를 익명화합니다.
    - 내장 미디어(media/*)는 원본 포맷 확장자(.svg, .emf, .wmf, .bmp, .jpg, .gif, .png)에 맞는 최소 유효 더미 데이터로 마스킹합니다.
#>

param(
    [string]$InputPath = $PSScriptRoot,
    [string]$OutputDir = (Join-Path $PSScriptRoot 'sanitized'),
    [string]$TextPlaceholder = "TEXT",
    [switch]$Empty,
    [bool]$BlankMediaImages = $true
)

if ($Empty) {
    $TextPlaceholder = ""
}

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Xml
Add-Type -AssemblyName System.Xml.Linq
Add-Type -AssemblyName System.Drawing

if ([string]::IsNullOrWhiteSpace($InputPath)) {
    $InputPath = (Get-Location).Path
}

if (-not $PSBoundParameters.ContainsKey('OutputDir')) {
    $baseForOut = if (Test-Path -LiteralPath $InputPath -PathType Leaf) {
        Split-Path -Parent $InputPath
    } else {
        $InputPath
    }
    if (-not [string]::IsNullOrWhiteSpace($baseForOut)) {
        $OutputDir = Join-Path $baseForOut 'sanitized'
    }
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path (Get-Location).Path 'sanitized'
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function New-BlankRasterBytes([System.Drawing.Imaging.ImageFormat]$format) {
    $bmp = New-Object System.Drawing.Bitmap(16, 16)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.Clear([System.Drawing.Color]::FromArgb(255, 220, 220, 220))
        } finally {
            $g.Dispose()
        }
        $ms = New-Object System.IO.MemoryStream
        try {
            $bmp.Save($ms, $format)
            return $ms.ToArray()
        } finally {
            $ms.Dispose()
        }
    } finally {
        $bmp.Dispose()
    }
}

function New-BlankSvgBytes {
    $svg = '<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 16 16"><rect width="16" height="16" fill="#DCDCDC"/></svg>'
    return $utf8NoBom.GetBytes($svg)
}

function New-BlankEmfBytes {
    $refBmp = New-Object System.Drawing.Bitmap(16, 16)
    try {
        $refG = [System.Drawing.Graphics]::FromImage($refBmp)
        try {
            $hdc = $refG.GetHdc()
            try {
                $ms = New-Object System.IO.MemoryStream
                try {
                    $frame = New-Object System.Drawing.RectangleF(0, 0, 16, 16)
                    $mf = New-Object System.Drawing.Imaging.Metafile(
                        $ms,
                        $hdc,
                        $frame,
                        [System.Drawing.Imaging.MetafileFrameUnit]::Pixel,
                        [System.Drawing.Imaging.EmfType]::EmfOnly)
                    try {
                        $mg = [System.Drawing.Graphics]::FromImage($mf)
                        try {
                            $mg.Clear([System.Drawing.Color]::FromArgb(255, 220, 220, 220))
                        } finally {
                            $mg.Dispose()
                        }
                    } finally {
                        $mf.Dispose()
                    }
                    return $ms.ToArray()
                } finally {
                    $ms.Dispose()
                }
            } finally {
                $refG.ReleaseHdc($hdc)
            }
        } finally {
            $refG.Dispose()
        }
    } finally {
        $refBmp.Dispose()
    }
}

function New-BlankWmfBytes {
    # Valid Aldus Placeable WMF (22-byte placeable header + 18-byte standard WMF header + SetWindowOrg/SetWindowExt + EOF)
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    try {
        [uint16[]]$placeableWords = @(
            0xCDD7, 0x9AC6, # Key = 0x9AC6CDD7
            0x0000,         # Handle = 0
            0x0000,         # Left = 0
            0x0000,         # Top = 0
            0x0010,         # Right = 16
            0x0010,         # Bottom = 16
            0x0060,         # Inch = 96
            0x0000, 0x0000  # Reserved = 0
        )
        [uint16]$checksum = 0
        foreach ($w in $placeableWords) {
            $checksum = [uint16]($checksum -bxor $w)
            $bw.Write([uint16]$w)
        }
        $bw.Write([uint16]$checksum)

        # Standard WMF Header (9 words = 18 bytes)
        # Records: Header(9 words) + SetWindowOrg(5 words) + SetWindowExt(5 words) + EOF(3 words) = 22 words
        $bw.Write([uint16]1)      # mtType = 1 (memory/disk)
        $bw.Write([uint16]9)      # mtHeaderSize = 9 words
        $bw.Write([uint16]0x0300) # mtVersion = 0x0300
        $bw.Write([uint32]22)     # mtSize = 22 words total
        $bw.Write([uint16]0)      # mtNoObjects = 0
        $bw.Write([uint32]5)      # mtMaxRecord = 5 words
        $bw.Write([uint16]0)      # mtNoParameters = 0

        # META_SETWINDOWORG (size=5 words, func=0x020B, y=0, x=0)
        $bw.Write([uint32]5)
        $bw.Write([uint16]0x020B)
        $bw.Write([int16]0)
        $bw.Write([int16]0)

        # META_SETWINDOWEXT (size=5 words, func=0x020C, y=16, x=16)
        $bw.Write([uint32]5)
        $bw.Write([uint16]0x020C)
        $bw.Write([int16]16)
        $bw.Write([int16]16)

        # META_EOF (size=3 words, func=0x0000)
        $bw.Write([uint32]3)
        $bw.Write([uint16]0x0000)

        $bw.Flush()
        return $ms.ToArray()
    } finally {
        $bw.Dispose()
        $ms.Dispose()
    }
}

$blankPngBytes = New-BlankRasterBytes ([System.Drawing.Imaging.ImageFormat]::Png)
$blankBmpBytes = New-BlankRasterBytes ([System.Drawing.Imaging.ImageFormat]::Bmp)
$blankJpgBytes = New-BlankRasterBytes ([System.Drawing.Imaging.ImageFormat]::Jpeg)
$blankGifBytes = New-BlankRasterBytes ([System.Drawing.Imaging.ImageFormat]::Gif)
$blankSvgBytes = New-BlankSvgBytes
$blankEmfBytes = New-BlankEmfBytes
$blankWmfBytes = New-BlankWmfBytes

function Get-DummyMediaBytes([string]$entryPath) {
    $ext = [System.IO.Path]::GetExtension($entryPath)
    if ([string]::IsNullOrEmpty($ext)) {
        return $blankPngBytes
    }
    switch ($ext.ToLowerInvariant()) {
        ".svg"  { return $blankSvgBytes }
        ".emf"  { return $blankEmfBytes }
        ".wmf"  { return $blankWmfBytes }
        ".bmp"  { return $blankBmpBytes }
        ".jpg"  { return $blankJpgBytes }
        ".jpeg" { return $blankJpgBytes }
        ".gif"  { return $blankGifBytes }
        default { return $blankPngBytes }
    }
}

function Get-LocalAttribute([System.Xml.Linq.XElement]$element, [string]$localName) {
    if ($null -eq $element) { return $null }
    return ($element.Attributes() | Where-Object { $_.Name.LocalName -eq $localName } | Select-Object -First 1)
}

function Read-SafeXDocument([string]$xmlText) {
    $settings = New-Object System.Xml.XmlReaderSettings
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $settings.IgnoreWhitespace = $false

    $sr = New-Object System.IO.StringReader($xmlText)
    try {
        $xr = [System.Xml.XmlReader]::Create($sr, $settings)
        try {
            return [System.Xml.Linq.XDocument]::Load($xr, [System.Xml.Linq.LoadOptions]::PreserveWhitespace)
        } finally {
            $xr.Dispose()
        }
    } finally {
        $sr.Dispose()
    }
}

function Read-EntryText([System.IO.Compression.ZipArchiveEntry]$entry) {
    $sr = New-Object System.IO.StreamReader($entry.Open(), [System.Text.Encoding]::UTF8, $true)
    try {
        return $sr.ReadToEnd()
    } finally {
        $sr.Dispose()
    }
}

function Write-EntryBytes([System.IO.Compression.ZipArchive]$zip, [string]$entryName, [byte[]]$bytes) {
    $ne = $zip.CreateEntry($entryName, [System.IO.Compression.CompressionLevel]::Optimal)
    $s = $ne.Open()
    try {
        $s.Write($bytes, 0, $bytes.Length)
    } finally {
        $s.Dispose()
    }
}

function Save-XDocToBytes([System.Xml.Linq.XDocument]$xdoc) {
    $ms = New-Object System.IO.MemoryStream
    try {
        $settings = New-Object System.Xml.XmlWriterSettings
        $settings.Encoding = $utf8NoBom
        $settings.Indent = $false
        $settings.OmitXmlDeclaration = ($null -eq $xdoc.Declaration)
        $xw = [System.Xml.XmlWriter]::Create($ms, $settings)
        try {
            $xdoc.Save($xw)
        } finally {
            $xw.Dispose()
        }
        return $ms.ToArray()
    } finally {
        $ms.Dispose()
    }
}

function Sanitize-DocumentXml([string]$xmlText) {
    $xdoc = Read-SafeXDocument $xmlText
    $root = $xdoc.Root
    if ($null -eq $root) { return $utf8NoBom.GetBytes($xmlText) }

    $guidAttr = Get-LocalAttribute $root "DocGuid"
    if ($null -ne $guidAttr) { $guidAttr.Value = "00000000-0000-0000-0000-000000000000" }

    foreach ($tag in @("Creator", "Modifier")) {
        foreach ($el in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq $tag })) {
            $v = Get-LocalAttribute $el "V"
            if ($null -ne $v) { $v.Value = "anon" } elseif (-not $el.HasElements) { $el.Value = "anon" }
        }
    }
    foreach ($tag in @("CreatedDate", "ModifiedDate")) {
        foreach ($el in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq $tag })) {
            $v = Get-LocalAttribute $el "V"
            if ($null -ne $v) { $v.Value = "2000-01-01 00:00:00" } elseif (-not $el.HasElements) { $el.Value = "2000-01-01 00:00:00" }
        }
    }
    foreach ($wm in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'WaterMark' })) {
        $t = Get-LocalAttribute $wm "Text"
        if ($null -ne $t -and -not [string]::IsNullOrWhiteSpace($t.Value)) { $t.Value = $TextPlaceholder }
    }
    foreach ($of in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'OrgField' })) {
        foreach ($aName in @("Name", "NameU", "Label", "Value", "V")) {
            $a = Get-LocalAttribute $of $aName
            if ($null -ne $a -and -not [string]::IsNullOrWhiteSpace($a.Value)) { $a.Value = "Field" }
        }
    }
    return Save-XDocToBytes $xdoc
}

function Sanitize-PageXml([string]$xmlText, [long]$pageNum, [ref]$textWipedCount) {
    $xdoc = Read-SafeXDocument $xmlText
    $root = $xdoc.Root
    if ($null -eq $root) { return $utf8NoBom.GetBytes($xmlText) }

    # 1. 페이지/레이어/도형 이름 익명화 (Type, ID, Layer, Traits는 유지)
    foreach ($aName in @("Name", "NameU")) {
        $pa = Get-LocalAttribute $root $aName
        if ($null -ne $pa) { $pa.Value = "Page-$pageNum" }
    }
    foreach ($layer in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Layer' })) {
        $idAttr = Get-LocalAttribute $layer "ID"
        $lid = if ($null -ne $idAttr) { $idAttr.Value } else { "0" }
        foreach ($aName in @("Name", "NameU")) {
            $la = Get-LocalAttribute $layer $aName
            if ($null -ne $la) { $la.Value = "Layer-$lid" }
        }
    }
    foreach ($sh in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Shape' })) {
        $idAttr = Get-LocalAttribute $sh "ID"
        $sid = if ($null -ne $idAttr) { $idAttr.Value } else { "0" }
        foreach ($aName in @("Name", "NameU")) {
            $sa = Get-LocalAttribute $sh $aName
            if ($null -ne $sa) { $sa.Value = "Shape-$sid" }
        }
    }

    # 2. 모든 TextBlock/Text 내부 텍스트(<tp> 및 <pp> 직속 텍스트 노드) 치환
    foreach ($tb in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'TextBlock' })) {
        $textEl = $tb.Elements() | Where-Object { $_.Name.LocalName -eq 'Text' } | Select-Object -First 1
        if ($null -eq $textEl) { continue }
        foreach ($pp in ($textEl.Elements() | Where-Object { $_.Name.LocalName -eq 'pp' })) {
            $hasTp = $false
            foreach ($tp in ($pp.Elements() | Where-Object { $_.Name.LocalName -eq 'tp' })) {
                $hasTp = $true
                if (-not [string]::IsNullOrWhiteSpace($tp.Value)) {
                    $tp.Value = $TextPlaceholder
                    $textWipedCount.Value++
                }
            }
            foreach ($node in @($pp.Nodes())) {
                if ($node -is [System.Xml.Linq.XText]) {
                    if (-not [string]::IsNullOrWhiteSpace($node.Value)) {
                        $node.Value = $TextPlaceholder
                        $textWipedCount.Value++
                    } elseif (-not $hasTp -and $node.Value.Length -gt 0) {
                        # 순수 공백 텍스트는 유지
                    }
                }
            }
        }
    }

    # 3. 구버전 RTF / TxtField 제거 및 치환
    foreach ($tEl in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Text' })) {
        $rtfAttr = Get-LocalAttribute $tEl "Rtf"
        if ($null -ne $rtfAttr -and -not [string]::IsNullOrWhiteSpace($rtfAttr.Value)) {
            $rtfAttr.Value = $TextPlaceholder
            $textWipedCount.Value++
        }
        foreach ($tf in ($tEl.Elements() | Where-Object { $_.Name.LocalName -eq 'TxtField' })) {
            $v = Get-LocalAttribute $tf "V"
            if ($null -ne $v -and -not [string]::IsNullOrWhiteSpace($v.Value)) {
                $v.Value = $TextPlaceholder
                $textWipedCount.Value++
            }
            if (-not $tf.HasElements -and -not [string]::IsNullOrWhiteSpace($tf.Value)) {
                $tf.Value = $TextPlaceholder
                $textWipedCount.Value++
            }
        }
    }

    # 4. 커스텀 속성(Properties/Prop), 코멘트, 하이퍼링크, Base64 Prompt/ShapeInfo, MathMml 제거/익명화
    foreach ($prop in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Prop' })) {
        foreach ($aName in @("Name", "NameU", "Label", "Prompt", "Value", "V", "Format")) {
            $a = Get-LocalAttribute $prop $aName
            if ($null -ne $a -and -not [string]::IsNullOrWhiteSpace($a.Value)) { $a.Value = "Prop" }
        }
        foreach ($child in $prop.Elements()) {
            foreach ($aName in @("V", "Value")) {
                $ca = Get-LocalAttribute $child $aName
                if ($null -ne $ca -and -not [string]::IsNullOrWhiteSpace($ca.Value)) { $ca.Value = "Prop" }
            }
            if (-not $child.HasElements -and -not [string]::IsNullOrWhiteSpace($child.Value)) {
                $child.Value = "Prop"
            }
        }
    }
    foreach ($el in @($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Comments' })) { $el.RemoveNodes() }
    foreach ($el in @($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'HyperLinks' })) { $el.RemoveNodes() }
    foreach ($el in @($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Prompt' })) {
        $v = Get-LocalAttribute $el "V"
        if ($null -ne $v) { $v.Value = "" }
        if (-not $el.HasElements) { $el.Value = "" }
    }
    foreach ($el in @($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'ShapeInfo' })) {
        $v = Get-LocalAttribute $el "V"
        if ($null -ne $v) { $v.Value = "" }
        if (-not $el.HasElements) { $el.Value = "" }
    }
    foreach ($el in @($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'MathMml' })) { $el.RemoveNodes() }

    # 5. 간트(Gantt) 태스크/컬럼/셀 이름 및 텍스트 익명화
    foreach ($col in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Column' })) {
        $na = Get-LocalAttribute $col "Name"
        if ($null -ne $na -and -not [string]::IsNullOrWhiteSpace($na.Value)) { $na.Value = "Col" }
    }
    foreach ($task in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'Task' })) {
        $na = Get-LocalAttribute $task "Name"
        if ($null -ne $na -and -not [string]::IsNullOrWhiteSpace($na.Value)) { $na.Value = "Task" }
    }
    foreach ($gc in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'GanttCell' })) {
        $ta = Get-LocalAttribute $gc "Text"
        if ($null -ne $ta -and -not [string]::IsNullOrWhiteSpace($ta.Value)) {
            $ta.Value = $TextPlaceholder
            $textWipedCount.Value++
        }
    }

    # 6. EDChart 차트 데이터시트 내 문자열 익명화 (숫자/구조는 유지)
    foreach ($ds in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'ChartDataSheet' })) {
        foreach ($sEl in ($ds.Descendants() | Where-Object { $_.Name.LocalName -eq 'String' })) {
            if (-not $sEl.HasElements -and -not [string]::IsNullOrWhiteSpace($sEl.Value)) {
                $sEl.Value = $TextPlaceholder
                $textWipedCount.Value++
            }
        }
    }
    foreach ($co in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'ChartOption' })) {
        foreach ($sEl in ($co.Descendants() | Where-Object { $_.Name.LocalName -eq 'String' })) {
            $nameAttr = Get-LocalAttribute $sEl "name"
            $n = if ($null -ne $nameAttr) { $nameAttr.Value } else { "" }
            if ($n -in @("name", "text", "subtext", "value") -and -not $sEl.HasElements -and -not [string]::IsNullOrWhiteSpace($sEl.Value)) {
                $sEl.Value = $TextPlaceholder
                $textWipedCount.Value++
            }
        }
    }

    # 7. 페이지 워터마크 익명화
    foreach ($wm in ($root.Descendants() | Where-Object { $_.Name.LocalName -eq 'WaterMark' })) {
        $t = Get-LocalAttribute $wm "Text"
        if ($null -ne $t -and -not [string]::IsNullOrWhiteSpace($t.Value)) { $t.Value = $TextPlaceholder }
    }

    return Save-XDocToBytes $xdoc
}

if (-not (Test-Path -LiteralPath $InputPath)) {
    Write-Host "[오류] 입력 경로를 찾을 수 없습니다: $InputPath" -ForegroundColor Red
    exit 1
}

if (Test-Path -LiteralPath $InputPath -PathType Leaf) {
    $item = Get-Item -LiteralPath $InputPath
    if ($item.Extension -ieq ".eddx") {
        $eddxFiles = @($item)
    } else {
        $eddxFiles = @()
    }
} else {
    $eddxFiles = @(Get-ChildItem -LiteralPath $InputPath -File -Filter "*.eddx" | Sort-Object Name)
}

if ($eddxFiles.Count -eq 0) {
    Write-Host "[안내] 대상 경로($InputPath)에 .eddx 파일이 없습니다." -ForegroundColor Yellow
    exit 0
}

if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

Write-Host "입력 경로: $InputPath" -ForegroundColor Cyan
Write-Host "출력 폴더: $OutputDir" -ForegroundColor Cyan
Write-Host "발견된 .eddx 파일: $($eddxFiles.Count)개 (원본은 절대 수정되지 않습니다)" -ForegroundColor Cyan
Write-Host "텍스트 치환값: '$TextPlaceholder' | 내장 이미지 마스킹: $BlankMediaImages" -ForegroundColor Cyan
Write-Host ""

$idx = 0
foreach ($file in $eddxFiles) {
    $idx++
    $outName = ("sample_{0:D2}.eddx" -f $idx)
    $outPath = Join-Path $OutputDir $outName
    if (Test-Path -LiteralPath $outPath) { Remove-Item -LiteralPath $outPath -Force }

    $textWiped = 0
    $thumbRemoved = 0
    $mediaBlanked = 0

    $inZip = [System.IO.Compression.ZipFile]::OpenRead($file.FullName)
    $outFs = New-Object System.IO.FileStream($outPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
    $outZip = New-Object System.IO.Compression.ZipArchive($outFs, [System.IO.Compression.ZipArchiveMode]::Create, $false)

    try {
        foreach ($entry in $inZip.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name)) { continue }
            $norm = $entry.FullName.Replace('\', '/').TrimStart('/')
            $lower = $norm.ToLowerInvariant()

            # 썸네일/미리보기 이미지 완전 삭제 (원본 텍스트 노출 방지)
            if ($lower.StartsWith("preview/") -or $lower -match "thumbnail") {
                $thumbRemoved++
                continue
            }

            # 내장 미디어 이미지 마스킹 (포맷별 유효 더미 데이터 기록)
            if ($BlankMediaImages -and $lower.StartsWith("media/")) {
                $dummyBytes = Get-DummyMediaBytes $norm
                Write-EntryBytes $outZip $norm $dummyBytes
                $mediaBlanked++
                continue
            }

            # document.xml 익명화
            if ($lower -eq "document.xml") {
                $txt = Read-EntryText $entry
                $bytes = Sanitize-DocumentXml $txt
                Write-EntryBytes $outZip $norm $bytes
                continue
            }

            # pages/pageN.xml 익명화
            if ($lower -match "^pages/page(\d+)\.xml$") {
                [long]$pNum = 0
                if (-not [long]::TryParse($Matches[1], [ref]$pNum)) {
                    $pNum = $idx
                }
                $txt = Read-EntryText $entry
                $bytes = Sanitize-PageXml $txt $pNum ([ref]$textWiped)
                Write-EntryBytes $outZip $norm $bytes
                continue
            }

            # 나머지 파일(theme.xml, rels/*.xml 등) 그대로 복사
            $inStream = $entry.Open()
            try {
                $ms = New-Object System.IO.MemoryStream
                try {
                    $inStream.CopyTo($ms)
                    Write-EntryBytes $outZip $norm $ms.ToArray()
                } finally {
                    $ms.Dispose()
                }
            } finally {
                $inStream.Dispose()
            }
        }
    } finally {
        $outZip.Dispose()
        $outFs.Dispose()
        $inZip.Dispose()
    }

    Write-Host ("  [OK] {0} -> {1}  (텍스트 {2}건 치환, 썸네일 {3}건 삭제, 미디어 {4}건 마스킹)" -f $file.Name, $outName, $textWiped, $thumbRemoved, $mediaBlanked) -ForegroundColor Green
}

Write-Host ""
Write-Host "완료! 결과 폴더: $OutputDir" -ForegroundColor Cyan
Write-Host "(전달 전 생성된 sample_XX.eddx 를 뷰어나 EdrawMax로 열어 민감 정보가 없는지 한번 확인해 주세요.)" -ForegroundColor Gray
