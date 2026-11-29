# LoadWatch

CPU와 메모리의 여유, 부하를 일으킨 작업, 최근 변화를 보여 주는 상주 앱.
새 작업을 하나 더 시작해도 될지 메뉴바나 트레이에서 확인한다.

## 플랫폼

| 폴더 | 상태 | 형태 |
|---|---|---|
| [`macos/`](macos/README.md) | 사용 중 | 메뉴바 앱(Swift) + 작업 슬롯 `slot`(Python) |
| [`windows/`](windows/README.md) | 사용 가능 | 트레이·오버레이(C#), 부하 분석과 CLI, 선택형 JSON 프로필 |

Windows에서는 [휴대용 ZIP](https://github.com/HealGaren/loadwatch/releases/download/windows-v0.2.1/LoadWatch-Windows.zip)을 풀고 `LoadWatch.Tray.exe`를 실행한다.

플랫폼마다 폴더 하나에 소스·빌드 스크립트·README 를 둔다. 빌드 산출물(`build/`)은 올리지 않는다.

## 플랫폼 공통 약속

새 플랫폼도 아래를 맞추면 세션·스크립트가 같은 방식으로 판정을 읽을 수 있다.

- 등급 3단계: 여유 · 빠듯 · 과부하. 기준은 [macOS README 의 등급 표](macos/README.md#등급).
- CLI `loadwatch status` 종료 코드: 0 여유 · 1 빠듯 · 2 과부하 · 3 앱 꺼짐.
- 감시 앱 자체 부하는 최소로(외부 명령을 매번 띄우지 않고 OS API 로 직접 읽기).
