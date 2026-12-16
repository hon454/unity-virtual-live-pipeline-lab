# 변경 기록

마일스톤마다 그 사이의 커밋을 type별로 모은다. 커밋 제목은 [Conventional Commits](https://www.conventionalcommits.org/) 형식 그대로 옮긴다.

## M1: 두 아바타가 녹화 안무를 추고 송출된다 (2026-12-16)

### 기능

- feat(tools): fetch candidate avatars and compare proportions (#36)
- feat(input): define standard motion frame, udp wire format and IMotionSource (#34)
- feat(tools): add bvh udp sender with realtime pacing (#39)
- feat(stage): build stage, two avatars and camera from code (#40)
- feat(input): add bvh udp adapter with bone mapping table (#43)
- feat(retarget): apply standard frames to vrm avatars via humanoid pose (#44)
- feat(output): send stage to obs via syphon with latency overlay (#46)
- feat(tools): add one-command demo launcher (#47)

### 시각 다듬기

- style(stage): polish visuals for m1 demo (#50)

### 테스트

- test(avatar): fetch seed-san and check univrm runtime loading in playmode

### 빌드와 패키지

- build(packages): add univrm, klaksyphon and klakndi with playmode smoke tests
- build(packages): add photon fusion 2.1.4 with a single-mode playmode smoke test
- build(packages): keep photon fusion sdk out of git and import it with a script

### 잡일

- chore(unity): create unity 6.7 urp project at repository root
- chore(tools): add bandai namco dance clips with attribution (#33)
- chore: add login-gated avatar candidates to comparison (#38)
- chore: set up obs scene and record 30s demo (#51)

### 문서

- docs: add project readme, handoff and unity gitignore
- docs: add agents guide, environment, plan, decisions and measurement docs
- docs: move avatar, mocap data and asset decisions from handoff into docs
- docs(environment): record obs studio install
- docs: restructure agent docs around routing, roadmap, architecture and pr workflow (#1)
- docs: add playtest gate, visual quality budget adr and single-mac network plan (#24)
- docs: add milestone dev log to closing workflow (#42)
- docs: note source of retarget test fixtures in assets (#45)
- docs: add source and license credits to readme (#48)
- docs: restructure pr template and require body file (#49)
- docs: apply m1 review fixes and rewrite readme for reviewers (#53)
- docs: write m1 dev log (#54)
- docs: record m1 end in roadmap and changelog (#55)
