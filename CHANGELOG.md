# 변경 기록

마일스톤마다 그 사이의 커밋을 type별로 모은다. 커밋 제목은 [Conventional Commits](https://www.conventionalcommits.org/) 형식 그대로 옮긴다.

## M5: 포트폴리오 마감 (2026-12-21)

### 기능

- feat(stage): polish visuals for m5 demo (#276)

### 수정

- fix(tools): wait for the previous demo's ports before starting a new one (#262)
- fix(input): read a vmc tool's hips position so the avatars stand at their own height (#268)
- fix(cleanup): blend back from standby slowly enough that deep knee bends stay under 20° a frame (#269)
- fix(input): raise webcam hands to ear height with the elbows out (#270)
- fix(cleanup): blend untracked bones back over a length that keeps each frame under 20° (#286)
- fix(retarget): keep hand placement from narrowing the upper arm (#287)

### 리팩터

- refactor: share quaternion helpers and constants copied across adapters (#264)
- refactor(stage): open every motion input through the input selector (#266)
- refactor(cleanup): split the standby layer out of MotionCleanup (#271)
- refactor(output): stop the vmc output from knowing the vmc adapter type (#288)

### 테스트

- test: cover the whole retargeter update for allocations and dedupe webcam test poses (#265)
- test: measure allocations with the profiler instead of GC byte counts (#273)
- test: share test helpers copied again in m5 and harden port tests (#289)

### 잡일

- chore: record the m5 portfolio demo (#277)

### 문서

- docs: add the m5 section to the roadmap (#261)
- docs: decide whether the standard frame marks untracked bones (adr) (#263)
- docs: move history and measurements out of architecture.md (#274)
- docs: review the whole readme (#275)
- docs: add the m5 portfolio demo to readme and evidence (#278)
- docs: fix architecture, readme and guide drift found in the m5 review (#290)
- docs: add after evidence for vmc tool hips height and standby return blend (#291)
- docs: move evidence numbers out of architecture to shrink it below m4 (#292)
- docs: embed the m5 demo as a github attachment in readme (#294)
- docs: embed the m4 demo as a github attachment in the dev log (#295)

## M4: 역할 세션과 장비 어댑터 (2026-12-19)

### 기능

- feat(tools): add mvn format sender (#155)
- feat(input): add mvn udp adapter (#156)
- feat(tools): add vmc format sender (#162)
- feat(input): add vmc udp adapter (#164)
- feat(tools): run stage demo with mvn input (#163)
- feat(tools): add webcam tracker (#172)
- feat(output): add vmc motion sender (#173)
- feat(tools): run stage demo with vmc input (#174)
- feat(input): add webcam udp adapter (#175)
- feat(stage): drive vrm expressions from face frame (#177)
- feat(cleanup): treat low confidence as occluded (#179)
- feat(tools): run stage demo with webcam input (#180)
- feat(cleanup): blend across motion source switches (#190)
- feat(network): add pose packet codec (#191)
- feat(console): switch motion input during play (#192)
- feat(network): add jitter buffer and interpolation for remote poses (#193)
- feat(cleanup): ease into a standby pose on long input loss (#194)
- feat(network): stream operator poses over a shared session (#195)
- feat(network): let the camera director cut the operator's stage (#200)
- feat(tools): launch two role clients with network impairment (#201)
- feat(stage): polish visuals for m4 demo (#202)
- feat(stage): cut the camera instead of sliding at clip boundaries (#209)
- feat(retarget): calibrate each avatar and detect foot contact on the source (#210)
- feat(tools): script the m4 demo run for recording (#216)
- feat(tools): show a timed step guide in the console during the webcam check (#221)
- feat(tools): print the step guide and timer in the terminal during the webcam check (#223)
- feat(retarget): place the avatar's hands for its own shoulder width (#232)

### 수정

- fix(input): stamp both vmc bundles of one pose with the same time (#178)
- fix(cleanup): keep feet above the floor when easing into standby from a crouch (#197)
- fix(retarget): skip foot lock and hide avatars until the first frame (#207)
- fix(input): let webcam arms recover after leaving the frame and start from the real pose (#219)
- fix(input): stand the webcam avatar's legs instead of holding the previous source's pose (#225)
- fix(input): make webcam arms match the person's arm direction (#228)
- fix(input): keep webcam forearms upright when the hands are held at face height (#230)
- fix(cleanup): blend a source switch over 1 s so deep knee bends stay under 20° a frame (#235)
- fix(demo): open the director window at 1280x720 (#251)
- fix(demo): give the director window pixels so it opens 1280x720 on retina (#252)

### 리팩터

- refactor(input): split shared udp receive code from bvh source (#148)
- refactor(input): keep the face channel order with the standard frame (#248)

### 테스트

- test(network): add shared mode connection smoke test (#146)
- test: share comparison test helpers and keep console tests off 39601 (#151)
- test(input): stop the vmc bundle test from depending on read timing (#199)
- test(network): record director numbers for the impairment check (#203)
- test(input): prepare the vmc tool exchange check (#237)
- test(input): exchange motion with an existing vmc tool (#239)

### 빌드와 패키지

- build: make first macos player build (#149)
- build(packages): copy photon sdk and app settings into new worktrees (#150)

### 잡일

- chore(tools): set up webcam tracker on this mac (#217)

### 문서

- docs: add m4 comparison tables and role diagram to readme (#215)
- docs: add m4 demo video to readme and evidence (#234)
- docs: fix the readme input table and architecture drift found in the m4 review (#247)

## M3: 캐릭터가 무대에서 아름답게 보인다 (2026-12-17)

### 기능

- feat(stage): center lighting and post-processing on the toon key light (#129)
- feat(avatar): switch avatars to unity toon shader on load (#132)
- feat(stage): light characters and the set with separate light layers (#135)
- feat(avatar): tune toon shader values for the stage on load (#136)

### 수정

- fix(stage): keep head shadows off the back wall and avatars under bloom (#138)
- fix(evidence): render evidence frames in hdr and re-record m3 videos (#144)

### 잡일

- chore: record m3 before and after demo (#139)

### 문서

- docs(avatar): evaluate replacing mtoon with another toon shader (#130)
- docs: open readme with the m3 stage and a correction off and on video (#140)
- docs: record unsplit post-processing and fix stale stage docs (#143)

## M2: 입력이 나빠져도 무대를 지킨다 (2026-12-17)

### 기능

- feat(tools): inject seeded dropout and occlusion faults into the sender (#69)
- feat(tools): inject seeded pose jitter into the sender (#72)
- feat(stage): switch stage avatars to vroid samples a and c (#73)
- feat(cleanup): fill occlusion and dropout gaps from the last pose (#81)
- feat(cleanup): smooth jitter with a per-bone one euro filter (#84)
- feat(stage): fix the late update order for ik and cameras (#88)
- feat(tools): compare cleanup settings under seeded faults (#87)
- feat(retarget): add foot locking with before and after (#90)
- feat(console): add operator console with source status and camera cuts (#96)
- feat(tools): record cleanup latency per fault and setting (#98)
- feat(console): toggle cleanup and foot lock and show latency (#100)
- feat(console): toggle sender faults from the console (#101)
- feat(stage): polish visuals for m2 demo (#106)

### 수정

- fix(tools): keep root position continuous when the sender loops (#67)
- fix(tools): keep facing continuous when the sender loops (#74)
- fix(tools): blend pose across loop boundaries in the sender (#80)
- fix(cleanup): blend back when cleanup is turned on during a fault (#121)

### 테스트

- test: move fusion tests into their own assembly (#71)
- test(stage): stabilize stage order test input (#95)

### 잡일

- chore: tidy m1 leftovers (#66)

### 문서

- docs: add next milestone check and tabbed progress board (#62)
- docs: split the capture rule by what is captured (#83)
- docs(roadmap): add vmc adapters to m3 scope and done criteria (#99)
- docs: list readme measurements instead of a table (#103)
- docs: record cleanup latency per fault and setting (#104)
- docs: keep videos in the repository instead of youtube (#107)
- docs: add m2 demo videos (#108)
- docs: insert m3 for toon character quality and move roles to m4 (#116)
- docs: align architecture and tooltips with m2 behavior (#120)
- docs: chart cleanup comparison and star m2 evidence (#122)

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
