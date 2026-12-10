<div align="center">

# Kuro-mir DayCarry Planner

**끝내지 못한 할 일은 완료할 때까지.**

월간 일정, 우선 할 일, 하고 싶은 일, 개발 일지, 아이디어를 한곳에 모은 Windows용 개인 플래너입니다.

**Windows · C# / WPF · .NET 8 · 개발 중인 프로토타입**

[미리보기](#미리보기) · [다운로드 및 실행](#다운로드-및-실행) · [주요 기능](#주요-기능) · [개발 및 기술 문서](#개발-및-기술-문서) · [향후 업데이트](#향후-업데이트)

</div>

## 미리보기

시연 영상은 아직 준비 중입니다. 주요 화면과 사용 흐름을 정리한 뒤 이 섹션에 추가할 예정입니다.

## 다운로드 및 실행

현재는 **소스 코드 기준의 프로토타입**입니다. 별도 배포용 실행 파일은 아직 제공하지 않습니다. Windows에서 소스를 내려받아 직접 빌드할 수 있습니다.

- **빌드 환경:** Windows, .NET 8 SDK
- **실행 환경:** Windows, .NET 8 데스크톱 런타임

저장소 루트에서 PowerShell을 열고 다음 명령을 실행합니다.

```powershell
dotnet publish .\Planner\Planner.csproj -c Release -o .\Planner\bin\Release\net8.0-windows\publish
.\Planner\bin\Release\net8.0-windows\publish\MySchedule.exe
```

이 방법은 Windows 시작프로그램에 바로가기를 등록하지 않습니다. 저장소 이름과 달리 실행 파일 이름은 현재 프로젝트 설정에 따라 `MySchedule.exe`입니다.

> [!WARNING]
> 현재 버전은 개인 기능 검증용이며 별도의 보안 검토를 거치지 않았습니다. 일정과 메모가 로컬 JSON에 암호화 없이 저장되므로 테스트용 데이터로 사용해 주세요. 비밀번호, API 키, 개인정보가 포함된 실제 일정은 입력하거나 공유하지 마세요.

## 주요 기능

### 월간 캘린더

이전·다음 달로 이동하거나 오늘로 돌아올 수 있습니다. 날짜 칸을 더블 클릭하면 해당 날짜의 목록이 열리고, 일정 제목을 눌러 내용을 수정할 수 있습니다.

### 완료할 때까지 남는 우선 할 일

선택한 날짜까지 시작된 미완료 우선 할 일은 날짜가 지나도 목록에 남습니다. 마감일이 있으면 마감일을 기준으로 정렬하고, 완료한 항목은 완료 날짜와 함께 별도 탭에서 확인할 수 있습니다. 세부 작업의 완료 상태도 따로 관리합니다.

### 하고 싶은 일과 아이디어

하고 싶은 일을 따로 기록하고 미완료·완료 상태로 나눠 볼 수 있습니다. 아이디어를 하고 싶은 일 목록에 추가해도 원본은 남으며, 같은 아이디어는 중복 추가되지 않습니다.

### 개발 일지

글을 프로젝트와 태그로 분류하고 필요한 기록만 찾아볼 수 있습니다. 개발 일지와 아이디어는 수정해도 처음 저장한 작성일이 유지됩니다.

### 먹색 야간 테마와 배치 편집

캘린더와 목록 영역의 위치·크기를 조절할 수 있습니다. 배치를 저장하면 다음 실행에도 적용됩니다.

## 개발 및 기술 문서

<details>
<summary><strong>기본 조작</strong></summary>

- **달력 · 코드 · 전구:** 일정, 개발 일지, 아이디어 화면을 전환합니다.
- **날짜 칸:** 더블 클릭 또는 초점을 둔 상태에서 Enter로 목록을 엽니다. 길게 누르거나 Space를 누르면 우선 할 일의 기준 날짜가 바뀝니다.
- **☰ → 오늘로 이동:** 이번 달과 오늘 기준의 우선 할 일로 돌아갑니다.
- **☰ → 설정 → 배치 편집:** 영역을 옮기거나 크기를 바꿉니다. 저장으로 적용하고, 취소 또는 Esc로 이전 배치로 돌아갑니다.

</details>

<details>
<summary><strong>프로젝트 구조</strong></summary>

| 위치 | 역할 |
| --- | --- |
| `Planner/Planner.csproj` | .NET 8 Windows 대상 및 WPF 프로젝트 설정 |
| `Planner/App.xaml.cs` | 앱 시작과 로컬 데이터 저장소 초기화 |
| `Planner/MainWindow.xaml` · `MainWindow.xaml.cs` | 메인 화면, 탭 전환, 배치 편집 |
| `Planner/MainCalendar.cs` · `ScheduleDialogs.cs` | 월간 캘린더, 일정 편집, 우선 할 일 목록 |
| `Planner/WishesWindow.cs` | 하고 싶은 일의 목록 및 편집 |
| `Planner/TextWorkspace.cs` · `WritingEditor.cs` | 개발 일지와 아이디어의 목록 및 편집 |
| `Planner/PlannerData.cs` · `Planner/PlannerLayout.cs` | 일정·메모 데이터 모델, 로컬 저장, 화면 배치 |
| `Planner/Charcoal.xaml` | 먹색 야간 테마 |
| `Install.ps1` | 빌드 및 선택적인 Windows 시작프로그램 등록 |

</details>

<details>
<summary><strong>로컬 데이터와 시작프로그램</strong></summary>

기록과 화면 배치는 기본적으로 `%LOCALAPPDATA%\MySchedule\planner.json`에 저장합니다. 이 버전의 저장 방식은 로컬 파일이며 클라우드 동기화를 제공하지 않습니다. 저장 파일에는 일정 제목, 메모, 작성일 등이 들어갈 수 있으므로 저장소나 이슈에 첨부하지 마세요.

`Install.ps1`을 옵션 없이 실행하면 빌드 후 현재 Windows 사용자의 시작프로그램에 바로가기를 등록합니다. 빌드만 할 때는 위 실행 절차를 사용하고, 기존 자동 시작을 끌 때는 `.\Install.ps1 -DisableStartup`을 사용합니다.

</details>

## 향후 업데이트

- 주요 화면 스크린샷과 **앱 사용 시연 영상** 추가
- Windows 실행 확인 후 배포 파일과 설치 안내 정리
- 로컬 저장 및 개인 데이터 처리의 보안 검토와 보완
- 실제 사용 중 발견한 문제와 개선 사항을 개발하면서 문서에 반영
