# Visio & EDDX Viewer

Windows에서 EDDX와 VSDX 도면을 읽기 전용으로 열고 PDF 또는 PNG로 내보낼 수 있습니다. 글꼴과 도형 배치가 원본과 다를 수 있습니다.

[최신 릴리스 다운로드](https://github.com/joongjoongjoong/visio_eddx_viewer/releases/latest)

- Ctrl+O로 열기, Ctrl+F로 텍스트 검색, F1로 도움말 열기
- 마우스 휠로 확대·축소, 드래그로 이동, 더블클릭으로 화면 맞춤

## 빌드

Windows에서 .NET SDK와 .NET Framework 4.8 대상 팩을 설치하고 아래 명령을 실행합니다.

```powershell
dotnet build EddxViewer.csproj -c Release
.\Tools\make_sha256.ps1
```

실행 파일과 SHA-256 파일은 `bin\Release\net48`에 생성됩니다.

## 테스트

```powershell
dotnet build tests/EddxViewer.Tests -c Release
.\tests\EddxViewer.Tests\bin\Release\net48\EddxViewer.Tests.exe --filter=Display.HelpShortcut
```

전체 회귀 테스트 중 일부는 별도 관리하는 `reference` 폴더의 예제 도면과 테스트 자료가 필요합니다.
