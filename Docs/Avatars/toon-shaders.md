# 툰 셰이더 교체 조사

아바타 머티리얼을 UniVRM의 MToon10(`VRM10/Universal Render Pipeline/MToon10`)에서 다른 툰 셰이더로 바꿀 때 무엇이 나아지고 무엇이 드는지 조사한 문서다(#112, [ADR-0003](../Decisions/0003-character-quality-milestone.md)). 바꿀지는 사람이 정한다. 이 문서는 셰이더를 바꾸지 않았고, 후보 셰이더와 패키지를 저장소에 넣지 않았다.

## 추천

> 2026-12-17 사용자가 이 추천과 달리 M3 안에서 Unity Toon Shader로 바꾸기로 정했다([결정 기록](../Decisions/README.md) "툰 셰이더"). 바꾼 경로와 식은 #131과 `ToonMaterialConverter`에 있다. 아래는 조사 당시의 기록이다.

**나중에.** M3의 조명·후처리 재조정(#126)과 MToon 값 맞추기(#110)를 MToon10으로 먼저 끝내고, 그 결과에서도 얼굴과 흰 옷이 날아가면 그때 Unity Toon Shader로 바꾸는 구현 이슈를 연다.

- M2 화면이 날아간 원인은 [ADR-0003](../Decisions/0003-character-quality-milestone.md)이 적은 대로 실사 기준의 조명과 후처리다. 두 후보의 가장 큰 장점(빛을 1로 자르는 기능. 아래 표의 "날아감 막기", "직접 확인"에서 빛 3에도 잘린 화소 0%)도 같은 증상을 셰이더 쪽에서 막는 것이라, #126이 원인을 고친 뒤에 남는 몫을 보고 정하는 편이 비용이 덜 든다.
- 바꾸는 비용은 셰이더 파일이 아니라 MToon 값을 옮기는 변환 코드와 그 근사에서 생기는 원작 모습의 차이다. 아바타 원작자는 모습을 MToon 값으로 정해 두었고, 두 후보 모두 MToon에서 옮기는 변환기를 두지 않았다.
- 나중에 바꾼다면 lilToon보다 Unity Toon Shader가 맞다. Unity 6.7 컴파일 오류를 고친 릴리스(0.16.0)가 있고, 패키지 레지스트리에서 받으며, 빈 프로젝트의 Forward+ 렌더러에서 추가 단계 없이 그려졌다. lilToon도 Unity 6000.7에서 그려졌지만 문서상 지원 버전이 2023.3까지이고, Unity 6 URP 관련 이슈가 열려 있으며, URP로 바꾸는 데 에디터 재시작이 들었다.

다시 볼 조건: #126과 #110이 끝난 뒤 M3 고정 구도의 얼굴 영역에서 흰색으로 잘린 화소가 남거나, 그림자 단계와 외곽선이 무대 조명 아래에서 보이지 않으면 `decision`으로 다시 연다.

## 비교 표

"직접"은 저장소 밖의 빈 프로젝트에서 확인한 것, "문서"는 출처만 읽은 것이다. 직접 확인한 조건은 아래 "직접 확인"에 있다.

| 기준 | MToon10 (지금) | lilToon | Unity Toon Shader (UTS3) |
| --- | --- | --- | --- |
| 버전 | UniVRM 0.131.5에 포함 | 2.4.1 (2026-10-20) | 0.16.1-preview (2026-10-30) |
| Unity 6000.7, URP 17.7 | 직접: 쓰는 중([Environment.md](../Environment.md) "패키지") | 문서: 지원 버전 2022.3, 2023.1\~2023.3, 확인 환경 2022.3.22f1·URP 14([문서 "対応状況"](https://lilxyzw.github.io/lilToon/ja_JP/first.html)), `package.json`의 `"unity": "2022.3"`. Unity 6 URP 이슈가 열려 있다([#311](https://github.com/lilxyzw/lilToon/issues/311), [#361](https://github.com/lilxyzw/lilToon/issues/361)). 직접(`toon-probe-2026-12-17`): 2.4.1이 오류 없이 컴파일되고 Forward+에서 그려졌다. 다만 URP를 켠 뒤 에디터를 한 번 다시 열어야 셰이더가 URP용으로 바뀌었고(로그 `[lilToon] Switch BRP to URP`), 그 전에는 분홍(오류 셰이더)으로 그려졌다. 처음 쓰는 프레임은 비어 있었다 | 문서: 최소 `"unity": "6000.0"`([package.json](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/package.json)), 0.16.0에서 "compile error in Unity 6.7"을 고쳤다([CHANGELOG](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/CHANGELOG.md)). preview 패키지다. 직접(`toon-probe-2026-12-17`): 0.16.1-preview가 오류 없이 컴파일되고 Forward+에서 첫 프레임부터 그려졌다 |
| 받는 법 | UniVRM git URL(지금 그대로) | UPM git URL `https://github.com/lilxyzw/lilToon.git?path=Assets/lilToon#2.4.1`([README](https://github.com/lilxyzw/lilToon)) | Unity 레지스트리 `com.unity.toonshader`([설치 문서](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/Documentation~/installation.md)). 의존 `com.unity.film-internal-utilities` 0.20.0-preview가 따라온다 |
| 머티리얼을 바꾸는 경로 | UniVRM의 `UrpVrm10MaterialDescriptorGenerator`가 VRM의 MToon 확장으로 만든다 | 아래 "바꾸는 경로" 둘 중 하나. MToon에서 옮기는 변환기는 없다(저장소에 MToon·VRM 관련 파일 없음) | 같다. 들어 있는 변환기는 이전 세대 툰 셰이더 머티리얼만 옮긴다([Material Converter](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/Documentation~/MaterialConverter.md)) |
| 드는 코드(어림) | 지금: `StageBuilder.ApplyAvatarLook` 외곽선 기준선 약 30줄 | 변환 약 200\~300줄과 EditMode 테스트. 셰이더 변형(`lilToon`, `Hidden/lilToonOutline`, 반투명 계열)을 렌더 모드와 외곽선 유무로 골라야 한다 | 변환 약 200\~300줄과 EditMode 테스트. 셰이더는 `Toon/Toon` 하나에 키워드로 모드를 고른다 |
| 외곽선 | 렌더러 기능 `MToonOutlineRenderFeature`가 있어야 그려진다. 폭은 월드·화면 단위, 폭 텍스처, 조명 섞기 | 외곽선 변형 셰이더(`Hidden/lilToonOutline`)가 패스를 가진다. 폭 마스크, 색 텍스처, 정점 색에 구운 법선으로 각진 모델도 매끈하게([輪郭線設定](https://lilxyzw.github.io/lilToon/ja_JP/advanced/outline.html)) | 셰이더 안의 `SRPDefaultUnlit` 패스가 그린다. 법선 방향 또는 균일 확대, 폭 맵, 기본색 섞기([Outline](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/Documentation~/Outline.md)). URP에서 Depth Priming이 꺼져 있어야 보인다([Known issues](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/Documentation~/Known-issue.md)). 이 프로젝트의 `PC_Renderer`는 꺼져 있다 |
| 그림자 단계 | 기본색과 그림자색 2단계, 경계(`shadingToony`, `shadingShift`)와 shift 텍스처 | 그림자색 3단계, 단계마다 범위·흐림·경계 색, AO 맵으로 그림자 잘 생기는 곳 지정([影設定](https://lilxyzw.github.io/lilToon/ja_JP/color/shadow.html)) | 기본색, 1차, 2차 그림자색 3단계와 단계별 경계(Step)·흐림(Feather), 셰이딩 등급 맵([Shading Step and Feather](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/Documentation~/ShadingStepAndFeather.md)) |
| 림 | 매개변수 림(색, fresnel 지수, lift), matcap, 조명 섞기 | 림 라이트, 림 그림자, 역광(backlight), matcap 여럿 | 림 라이트(광원 방향 마스크, 반대편 림), matcap, 머리카락 띠(Angel Ring) |
| 얼굴 그림자 | 전용 기능 없음. shading shift 텍스처로 얼굴 그림자를 미리 밀어 둔다 | 전용 기능 없음(SDF 얼굴 그림자 없음). 그림자 마스크, AO 맵, "影を受け取る" 끄기로 얼굴에 지는 그림자를 막는다 | 전용 기능 없음(SDF 얼굴 그림자 없음). 셰이딩 등급 맵과 시스템 그림자 받기 끄기로 막는다 |
| 날아감 막기 | 셰이더에 빛 상한이 없다. 빛 세기가 그대로 곱해진다 | "明るさの上限"(`_LightMaxLimit`, 기본 1)으로 빛을 자른다([ライティング設定](https://lilxyzw.github.io/lilToon/ja_JP/base/lighting.html)) | "Limit Light Intensity"(`_Is_Filter_LightColor`, 기본 켬)로 빛을 1로 자른다([Scene Light](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/Documentation~/SceneLight.md)) |
| 라이선스 | MIT([UniVRM LICENSE](https://github.com/vrm-c/UniVRM/blob/master/LICENSE.txt)) | MIT([LICENSE](https://github.com/lilxyzw/lilToon/blob/master/Assets/lilToon/LICENSE)). 제3자 고지는 [Third Party Notices.md](https://github.com/lilxyzw/lilToon/blob/master/Assets/lilToon/Third%20Party%20Notices.md) | Unity Companion License, Unity에 의존하는 프로젝트에서 쓸 수 있다([LICENSE.md](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/LICENSE.md), [Unity Companion License](https://unity.com/legal/licenses/unity-companion-license)). 샘플의 캐릭터 에셋은 라이선스가 따로 있다 |
| 저장소에 넣는지([Assets.md](../Assets.md) "저장소" 칸 기준) | 넣지 않음. `Packages/manifest.json`의 git URL로 받는다 | 라이선스로는 넣을 수 있지만 넣지 않는다. manifest의 git URL(태그 고정)로 받으면 된다 | 넣지 않음. manifest의 레지스트리 버전으로 받는다. 샘플은 가져오지 않는다 |

## 바꾸는 경로

UniVRM 0.131.5의 `Vrm10.LoadPathAsync`는 `IMaterialDescriptorGenerator materialGenerator` 인자를 받는다. 지금 무대(`StageBootstrap`)와 테스트는 이 인자를 주지 않아 URP에서는 `UrpVrm10MaterialDescriptorGenerator`가 MToon 확장을 MToon10 머티리얼로 만든다. 바꾸는 길은 둘이다.

| 경로 | 하는 일 | 장점 | 단점 |
| --- | --- | --- | --- |
| 불러오면서 바꾼다 | `IMaterialDescriptorGenerator`를 구현해 `UrpVrm10MToonMaterialImporter` 대신 VRM의 `VRMC_materials_mtoon` 값을 읽어 후보 셰이더의 `MaterialDescriptor`(셰이더, 텍스처 슬롯, 값)를 만든다. MToon이 아닌 머티리얼은 기본 생성기에 넘긴다 | 머티리얼을 한 번만 만든다. 무대와 테스트가 같은 생성기를 쓰면 경로가 하나다 | glTF 확장을 직접 읽는다. UniVRM을 올릴 때 이 클래스부터 확인해야 한다 |
| 불러온 뒤 바꾼다 | 지금 `StageBuilder.ApplyAvatarLook`처럼 불러온 머티리얼을 돌며 `MToon10Context`로 값을 읽고, 후보 셰이더 머티리얼을 새로 만들어 텍스처와 값을 옮긴다 | 읽는 쪽이 UniVRM의 공개 API(`MToon10Context`)라 단순하다. 지금 코드 자리 그대로다 | 머티리얼을 두 번 만들고 MToon 머티리얼을 버린다. 테스트가 무대를 거치지 않고 불러오면 MToon 그대로다 |

어느 길이든 값은 근사로 옮긴다. MToon의 `shadingToony`·`shadingShift`는 lilToon의 `_ShadowBorder`·`_ShadowBlur`, UTS의 `_BaseColor_Step`·`_BaseShade_Feather`로 식을 맞춰야 하고, 둘째 그림자 단계와 빛 상한은 MToon에 없는 값이라 무대 기준값을 새로 정한다. 표정의 머티리얼 값 바인딩(VRM 표정의 `materialColorBinds`, `textureTransformBinds`)은 MToon 속성 이름을 쓰므로 바꾼 셰이더의 이름으로 다시 잇는 코드가 따로 든다. AvatarSample_A·C는 머티리얼이 7개씩이고 모두 MToon10이다([comparison.md](comparison.md)).

## 바꾸면 달라지는 것

**다시 찍는 Evidence.** 이미 [Evidence 연대표](../Evidence/README.md)에 있는 M1·M2 기록은 그때의 모습이라 다시 찍지 않는다. M3 완료 기준의 구도별 전후 이미지와 전후 영상([ROADMAP.md](../ROADMAP.md) "M3")은 마지막 셰이더로 찍어야 하므로, 셰이더를 바꾼다면 M3 "후" 기록을 찍기 전에 정해야 한다. #126과 #110이 MToon10 기준으로 찍은 중간 기록은 교체 뒤 다시 찍는다.

**깨지는 테스트와 바뀌는 코드.**

| 파일 | 지금 MToon에 기대는 곳 | 바꾸면 |
| --- | --- | --- |
| `Assets/Tests/PlayMode/StageTests.cs` `Stage_VisualBaseline_IsPresent` | `StageBuilder.HasOutlineFeature()`가 참이고 아바타마다 `OutlinedMaterials > 0` | 실패한다. 외곽선 확인을 새 셰이더의 외곽선 값으로 바꿔야 한다 |
| `Assets/Tests/PlayMode/StageTests.cs` `Stage_RendersFixedCameraPng` | 로그에 `mtoon=` 개수를 쓴다 | 통과하지만 값이 0이 된다 |
| `Assets/Tests/PlayMode/AvatarComparisonTests.cs` | 표의 "MToon10 재질" 칸 | 셰이더 지원 여부만 단언하므로 통과한다. 불러오는 경로를 바꾸면 칸 이름과 값이 바뀐다 |
| `Assets/Tests/PlayMode/AvatarPackageSmokeTests.cs` | 셰이더가 지원되는지만 본다 | 그대로 통과한다 |
| `Assets/VirtualLive/Stage/StageBuilder.cs` | `MToon10Context`로 외곽선 기준선을 건다 | 새 셰이더의 외곽선 값으로 바꾼다 |
| `Assets/VirtualLive/Stage/StageBootstrap.cs`, `Assets/VirtualLive/Editor/StageEditorSetup.cs` | `MToonOutlineRenderFeature` 경고와 메뉴 | 후보가 셰이더 안에서 외곽선을 그리면 필요 없어진다 |
| [ARCHITECTURE.md](../ARCHITECTURE.md), [Environment.md](../Environment.md), [Assets.md](../Assets.md) "셰이더" | MToon10과 외곽선 렌더러 기능 | 고친다 |

## 직접 확인

저장소 밖 임시 폴더에 빈 프로젝트를 만들어 세 셰이더를 같은 장면에 그렸다. 프로젝트는 확인 뒤 지웠다.

- **실행 라벨:** `toon-probe-2026-12-17`
- **조건:** Apple Silicon Mac, Unity 6000.7.0f1 batch 모드(그래픽 있음, Metal), URP 17.7.0 Forward+, Depth Priming 꺼짐, 렌더러에 `MToonOutlineRenderFeature`. 패키지는 UniVRM 0.131.5(git 태그), lilToon 2.4.1(git 태그), Unity Toon Shader 0.16.1-preview(레지스트리). 지름 1 m 구 셋을 6 m 앞 카메라(FOV 30°)로 900×300 sRGB 8비트 렌더 텍스처에 그렸다. 후처리와 톤매핑은 없다. 머티리얼은 같은 기본색(sRGB 1, 0.88, 0.82)과 그림자색(0.85, 0.62, 0.6), 검은 외곽선 약 1 cm다. 셰이더 고유 값은 기본값 그대로다(lilToon `_LightMaxLimit` 1, UTS `_Is_Filter_LightColor` 켬). 주광은 방향광 하나(그림자 없음), 환경광은 단색(0.25, 0.25, 0.3)이다. 프레임마다 두 번 그려 두 번째를 읽었다.
- **재현:** 빈 프로젝트의 `Packages/manifest.json`에 위 세 패키지와 URP를 넣고, 에디터 스크립트로 URP 애셋을 만들어 지정한 뒤 에디터를 한 번 다시 열고, 구를 그려 화소를 센다. 스크립트는 저장소에 넣지 않았다.

| 셰이더 | 컴파일 오류 | 외곽선 화소 | 흰색으로 잘린 화소, 빛 0.3 | 빛 1 | 빛 3 |
| --- | --- | --- | --- | --- | --- |
| MToon10 | 0 | 280 | 0.0% | 83.7% | 100.0% |
| lilToon (`Hidden/lilToonOutline`) | 0 | 284 | 0.0% | 0.0% | 0.0% |
| UTS (`Toon/Toon`) | 0 | 277 | 0.0% | 0.0% | 0.0% |

- **흰색으로 잘린 화소:** 구 안쪽 원(반지름 44 px)에서 RGB가 모두 0.98을 넘는 화소의 비율. 빛은 방향광 세기다.
- **외곽선 화소:** 구 가장자리 고리(반지름 44\~54 px)에서 가장 밝은 채널이 0.08 아래인 화소 수. 0이 아니면 외곽선이 그려졌다.
- MToon10은 빛이 1만 돼도 밝은 쪽이 하얗게 잘렸다. 두 후보는 빛을 3으로 올려도 기본색(가운데 화소 1.0, 0.878, 0.82)에서 멈췄다. 빛 상한이 기본으로 켜져 있기 때문이다.
- 무대에는 톤매핑과 블룸이 있어 이 숫자가 그대로 무대 화면의 숫자는 아니다. 같은 빛에서 셰이더가 내는 값의 차이만 보여 준다. 실제 아바타 텍스처와 표정, 그림자 단계 모습은 그리지 않았다.
- 빛 0.3에서 MToon10과 lilToon은 환경광을 더 많이 섞어 UTS보다 밝았다(가운데 화소 회색 0.50 대 0.27).

## 보지 않은 후보

- 에셋 스토어의 유료 툰 셰이더: 저장소를 받는 사람이 같은 화면을 다시 만들 수 없다([ADR-0002](../Decisions/0002-visual-quality-budget.md)는 에셋을 사지 않는다).
- Built-in 렌더 파이프라인 전용 셰이더(VR SNS용 셰이더 다수): URP에서 돌지 않는다.
- 셰이더 그래프로 직접 만드는 툰 셰이더: 셰이더를 고르는 일이 아니라 만드는 일이라 이 조사의 범위 밖이다.
