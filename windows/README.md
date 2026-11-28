# LoadWatch for Windows

트레이 아이콘 색으로 새 작업을 시작할 여유가 있는지 본다. 아이콘을 클릭하면 오버레이가 열리고, CPU 추이와 부하를 일으킨 프로세스를 볼 수 있다.

## 실행

1. [Windows ZIP](https://github.com/HealGaren/loadwatch/releases/download/windows-v0.1.0/LoadWatch-Windows.zip)을 내려받아 원하는 폴더에 압축을 푼다.
2. `LoadWatch.Tray.exe`를 실행한다. Windows 10/11의 .NET Framework 4.x를 사용한다. 관리자 권한과 WSL은 필요하지 않다.
3. 상시 사용하려면 트레이 아이콘이나 오버레이를 우클릭해 **로그인 시 시작**을 켠다. ZIP을 풀어 둔 경로에서 시작된다.

제목 표시줄을 드래그해 옮긴다. 패널을 더블클릭하면 CPU와 메모리만 보이는 작은 보기로 바뀐다. **클릭 통과**를 켜면 오버레이 아래 창을 조작할 수 있고, 트레이 메뉴에서 다시 끌 수 있다. 위치와 보기 설정은 사용자별로 기억한다. 닫기 버튼은 트레이로 숨기고, 우클릭 메뉴의 **종료**가 측정을 끝낸다. 보조 모니터를 분리하면 남은 화면으로 이동한다.

## 측정과 등급

5초 간격으로 Windows API에서 시스템 CPU, 물리 메모리와 프로세스 시간을 읽는다. 오버레이의 그래프는 최근 3분 CPU이며, 판정은 최근 30초의 시간 가중 평균을 쓴다. 시작 직후에는 확보된 구간만 사용한다. 등급이 바뀌면 트레이 알림이 뜬다.

| 등급 | 새 세션 | 조건 |
|---|---|---|
| 여유 | 가능 | 아래 조건에 해당하지 않음 |
| 빠듯 | 보류 | CPU 30초 평균 55% 이상 또는 물리 메모리 92% 이상 사용 |
| 과부하 | 금지 | CPU 30초 평균 80% 이상 또는 Windows 메모리 부족 신호 |

CPU 과부하는 75% 미만, 빠듯은 50% 미만에서 풀린다. 메모리 부족은 Windows의 low-memory resource notification으로 판단한다. 발열은 등급 계산에서 제외한다.

상세 보기에는 시스템 전체 CPU 대비 상위 원인 3개가 나온다. 빌드 도구·WSL·Docker·브라우저·Codex/Claude 등을 실행 파일 이름으로 묶고, 나머지는 프로세스 이름으로 표시한다. 보호되거나 샘플 사이에 종료된 프로세스 등으로 설명되지 않은 CPU는 **시스템·미집계**로 표시한다. 그룹 메모리는 작업 집합의 합이어서 공유 페이지가 중복될 수 있다.

## WSL pc-monitor 연동

기존 STT·디스코드봇용 pc-monitor가 실행 중이면 Windows에서 `http://127.0.0.1:3010/api/overlay`를 읽어 GPU·VRAM, 봇·STT 서비스 상태, STT 세션 수와 인식 지연 p95를 표시한다. 우클릭 메뉴에서 기존 대시보드를 열 수 있다. 응답이 없거나 오래된 경우 Windows 측정은 계속되고, 값이 없는 지표는 대시로 표시한다. **WSL pc-monitor 연동**을 끄면 로컬 HTTP 조회도 멈춘다. 이 선택 지표들은 Windows 부하 등급에 영향을 주지 않는다.

## CLI

압축을 푼 폴더에서 PowerShell로 실행한다.

```powershell
.\loadwatch.exe status
$LASTEXITCODE
.\loadwatch.exe json
```

`status` 종료 코드는 macOS판과 같은 0(여유), 1(빠듯), 2(과부하), 3(앱 꺼짐·측정 중단)이다. 마지막 갱신이 30초를 넘으면 측정 중단으로 본다. `json`은 앱이 종료된 뒤에도 마지막 스냅샷을 출력하므로 시각은 `updatedAt`에서 확인한다. 상태 파일은 `%LOCALAPPDATA%\LoadWatch\state.json`이다. 작업 슬롯(`slot`)은 macOS판에서 제공한다.

## 소스에서 빌드·검증

```powershell
cd windows
powershell -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
.\build\LoadWatch.Tray.exe
```

`build.ps1`은 Windows에 포함된 C# 컴파일러로 트레이 앱과 CLI를 빌드한다. `test.ps1`은 같은 빌드 후 등급 경계와 회복, 부가 지표 파싱, WSL 없이 수행하는 Windows 실측을 검사한다.
