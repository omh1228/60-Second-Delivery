using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif

// 택배기사: 60초 배송
// 씬에 아무것도 배치하지 않아도 Play를 누르면 이 스크립트가 맵, 자동차, UI, 결과 화면을 모두 만든다.
public class DeliveryGame : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        new GameObject("DeliveryGame").AddComponent<DeliveryGame>();
    }

    // ===== 규칙 값 (기획서 기준) =====
    const float GameTime = 60f;      // 한 판 60초
    const float StunTime = 1.0f;     // 충돌 시 기절 1초 (v2.5: 1.5 → 1초, 기절 중에도 천천히 이동 가능, 배송은 불가)
    const float StunMoveMul = 0.5f;  // 기절 중 이동 속도 배율
    const float PlayerSpeed = 3.6f;
    const float DeliverRange = 1.4f; // 배송 버튼이 활성화되는 거리
    static readonly int[] StarDeliveries = { 10, 20, 30 }; // 별 1, 2, 3개에 필요한 배송 건수
#if UNITY_WEBGL && !UNITY_EDITOR
    // Assets/Plugins/WebGL/NameInput.jslib 의 함수 (PC 브라우저에서 한글 입력용)
    [System.Runtime.InteropServices.DllImport("__Internal")]
    static extern void OpenNamePrompt(string current, int maxLen);
#endif

    // ===== Firebase (10강: 게스트 로그인 + 점수 저장) =====
    // 데이터베이스 주소 (끝에 / 없이)와 웹 API 키. API 키는 비밀번호가 아니라 프로젝트 꼬리표 (강의노트 2.6)
    public const string FirebaseUrl = "https://networkprog2026-e1a48-default-rtdb.asia-southeast1.firebasedatabase.app";
    const string ApiKey = "AIzaSyBTLtYqTlL4sH4VgGyye-fhfbDL9yQsk1k";
    // 로그인 결과. static이라 어디서든 DeliveryGame.Uid 로 읽을 수 있음
    public static string Uid = "", IdToken = "", GuestName = "";
    float tokenTime;                 // idToken을 받은 시각 (1시간 만료 대비)
    const int RankShow = 5;          // 결과 화면에 보여 줄 순위 수
    const float RankRefresh = 5f;    // 결과 화면에서 랭킹을 다시 불러오는 간격(초)
    const int NameMax = 10;          // 이름 최대 글자 수

    const string BestKey = "BestScoreV2"; // 점수 공식이 바뀌어서 예전 최고 기록과 따로 저장
    const string GameVersion = "v2.5";  // 화면 아래 가운데에 표시되는 버전 (빌드할 때마다 올리기)
    const int MaxOrders = 2;         // 동시에 뜨는 배송지 최대 개수
    const float MapHalfW = 12f;      // 맵 절반 너비. 화면 약 3장 폭 (넓히거나 좁히려면 이 값만 바꾸면 됨)

    class Box { public Transform t; public SpriteRenderer sr; public Vector2 size; }
    class Car : Box { public float speed; }
    class Order { public int house; public float timer, limit; public bool urgent; } // 배송지 하나 (제한시간은 배송지마다 따로 흐름). urgent = 급배송

    // ===== 기말 v2.5: 아이템, 급배송, 화면 피드백 =====
    class Item { public Transform t; public SpriteRenderer sr; public int type; public float life; }   // type 0 = 시계, 1 = 무적 헬멧
    class Popup { public Transform t; public TextMesh tm; public float life; public Color color; }      // 떠오르며 사라지는 글자
    readonly List<Item> items = new List<Item>();
    readonly List<Popup> popups = new List<Popup>();
    const float ItemFirst = 8f;        // 시작 후 첫 아이템이 나오는 시각
    const float ItemEvery = 11f;       // 그다음 아이템 간격
    const float ItemLife = 8f;         // 아이템이 길에 남아 있는 시간 (마지막 2초는 깜빡임)
    const float ClockBonus = 5f;       // 시계: 남은 시간 +5초
    const float HelmetTime = 1.5f;     // 무적 헬멧: 1.5초 동안 차에 부딪혀도 기절하지 않음
    const float ShoeTime = 3f;         // 번개 신발: 3초 동안 빨라짐
    const float ShoeMul = 1.6f;        // 번개 신발 이동 속도 배율
    static readonly string[] ItemKeys = { "clock", "helmet", "shoe" };   // 이벤트 기록용 이름 (소문자)
    static readonly string[] ItemNames = { "시계", "무적 헬멧", "번개 신발" };
    static readonly string[] ItemDesc = { "남은 시간 +5초", "1.5초 동안 차에 부딪혀도 기절하지 않아요", "3초 동안 이동 속도 1.6배" };
    const float UrgentChance = 0.25f;  // 20초 이후 새 배송지가 급배송일 확률
    const float UrgentLimit = 0.6f;    // 급배송 제한시간 배율 (더 짧음)
    float itemTimer, invincibleTimer, shakeTimer;
    int urgentDone, itemsGot;
    Sprite circle;
    AudioClip sItem;
    static readonly Color ClockCol = Hex("#FFFFFF");

    Camera cam;
    Sprite square, triangle;
    // 그림 (Assets/Resources/Art 폴더의 PNG). 파일이 없으면 예전처럼 사각형으로 그린다
    Sprite[] artHouse;
    Sprite artCar, artMoto, artTruck, artCourier;
    readonly List<SpriteRenderer> houseGlows = new List<SpriteRenderer>();
    bool HasHouseArt { get { return artHouse != null && artHouse.Length > 0; } }
    Material spriteMat;
    Font font;
    float viewHalf;                  // 지금 카메라에 보이는 절반 너비

    Box player;
    readonly List<Box> houses = new List<Box>();
    readonly List<Car> cars = new List<Car>();
    // 차선 4개: 집 두 줄 사이에 2개, 아래 집 줄과 인도 사이에 2개
    // v2.5: 맨 아래 차선을 없애고 도로 폭을 1 → 1.3으로 넓힘 (피할 공간이 넓어짐)
    const float RoadH = 1.3f;                          // 도로 한 줄의 높이
    readonly float[] lanes = { 3.1f, 1.8f, -0.65f };
    readonly float[] laneDir = { 1f, -1f, 1f };        // 차선마다 달리는 방향 (오른쪽 +1, 왼쪽 -1)
    readonly float[] houseRows = { 4.35f, 0.575f };    // 집 두 줄의 높이
    const float SidewalkY = -1.9f;                      // 인도(출발 위치) 높이
    const int MotoLane = 1;                       // 오토바이 전용 차선 번호 (0부터 위에서 아래로. 1 = 집 두 줄 사이 아래쪽 차선)
    const float CarGap = 0.4f;                    // 같은 차선에서 앞차와 유지하는 최소 간격
    const float HitScale = 0.9f;                  // 충돌 판정 크기 (1이면 보이는 크기 그대로, 작을수록 관대함)
    readonly List<Order> orders = new List<Order>();
    readonly SpriteRenderer[] barBgs = new SpriteRenderer[MaxOrders];
    readonly SpriteRenderer[] barFills = new SpriteRenderer[MaxOrders];
    readonly SpriteRenderer[] markers = new SpriteRenderer[MaxOrders];
    readonly SpriteRenderer[] arrows = new SpriteRenderer[MaxOrders];

    // 상태
    bool playing;
    float timeLeft, stunTimer;
    int score, success, fail, combo, maxCombo, stage;
    int lastHouse = -1;              // 방금 끝난 배송지 (바로 같은 집이 다시 나오지 않게)

    // UI
    Text scoreText, timeText, infoText, hintText, resultText, starText;
    Image deliverImg;
    GameObject resultPanel, startPanel, loginPanel;
    GameObject doubleButton;          // 결과 화면의 '광고 보고 아이템 1개' 버튼 (v2.5: 점수 2배 대신)
    bool doubled;                     // 이번 판에 광고 보상을 받았는가 (한 판에 한 번)

    // ===== 결제 (13강) =====
    GameObject coinDoubleButton;      // 결과 화면의 '광고 보고 코인 받기' 버튼 (v2.5)
    bool spending;                    // 코인을 깎는 중 (두 번 눌러 두 번 깎이지 않게)
    int rewardKind;                   // 보상형 광고로 받을 것: 0 = 아이템, 1 = 코인
    const int AdCoins = 20;           // 광고 한 번에 받는 코인
    const int ItemPrice = 20;         // 상점 아이템 가격 (코인)
    const int ItemMax = 9;            // 아이템 한 종류를 최대 몇 개까지 가질 수 있나
    int invClock, invHelmet, invShoe; // 가지고 있는 아이템 (다음 판에도 남음, 1·2·3번 키나 칸을 눌러 사용)
    Text clockBuyText, helmetBuyText, shoeBuyText;
    readonly Image[] slotImg = new Image[3], slotIcon = new Image[3], slotCool = new Image[3];   // 플레이 중 아이템 칸
    readonly Text[] slotCount = new Text[3], slotTimer = new Text[3];
    Sprite shoeIcon, stickSprite, knobSprite, whiteSprite;
    float speedTimer;                 // 번개 신발 남은 시간
    Text bonusText; float bonusTimer; // 시계를 쓰면 타이머 옆에 '+5'
    GameObject tipPanel; Text tipText;   // 아이템 칸을 꾹 누르면 설명
    int pressSlot = -1; float pressTime; bool tipShown;
    Sprite clockIcon, helmetIcon;     // 아이템 그림 (코드로 그림)
    float carEdge = MapHalfW + 2.5f;  // 차가 반대편으로 넘어가는 x (화면 밖)
    readonly List<int> pendingCars = new List<int>();   // 화면 밖 입구 자리가 빌 때까지 기다리는 차
    static readonly float[] CrossX = { -9.3f, -4.1f, 1.1f, 6.3f };   // 가운데 잔디를 건너는 골목길 x
    const float CrossHalf = 0.6f;     // 골목길 반 폭
    const float MidGrassBottom = 0f, MidGrassTop = 1.15f;   // 가운데 잔디 (집 줄) 아래, 위 경계
    Button clockBuyButton, helmetBuyButton, shoeBuyButton;
    float graceTimer;                 // 부딪힌 뒤 잠깐 무적 (연속 기절 방지)
    const float HitGrace = 0.5f;      // 기절이 끝난 뒤 추가 무적 시간 (1 → 0.5초)
    const float SpawnGap = 2.2f;      // 새 차를 같은 차선의 다른 차와 띄우는 최소 간격
    readonly TextMesh[] arrowLabels = new TextMesh[MaxOrders];   // 화살표 위 남은 초
    Text coinText, shopStatus, coinBuyText, noAdsBuyText;
    Button coinBuyButton, noAdsBuyButton;


    // ===== 광고 (11강) =====
    static int playCount;             // 다시 하기를 누른 횟수
    static float lastAdTime = -999f;  // 마지막 전면 광고를 띄운 시각
    public float adCooldown = 30f;    // 전면 광고 사이의 최소 간격(초). 테스트할 때는 Play 중 Inspector에서 10으로
    Text startBestText, rankText, loginStatus, userText;
    InputField nameInput;
    CanvasScaler uiScaler;
    Text verText;
    AudioSource sfx;
    AudioClip sDeliver, sComboUp, sHit, sFail, sEnd;
    string playerName = "익명";
    VirtualStick stick;

    static readonly Color Blue = Hex("#3A7BD5");
    static readonly Color Road = Hex("#5B5F66");
    static readonly Color Grass = Hex("#8BC34A");
    static readonly Color Yellow = Hex("#FFD23F");
    static readonly Color Red = Hex("#E5484D");
    static readonly Color HouseCol = Hex("#EAD7B7");
    static readonly Color Orange = Hex("#FF9F1C");

    static Color Hex(string h) { Color c; ColorUtility.TryParseHtmlString(h, out c); return c; }

    void Start()
    {
        SetupSounds();
        cam = Camera.main;
        if (cam == null)
        {
            var cgo = new GameObject("Main Camera");
            cgo.tag = "MainCamera";
            cam = cgo.AddComponent<Camera>();
            cgo.AddComponent<AudioListener>();
        }
        cam.orthographic = true;
        cam.orthographicSize = 6f;
        cam.transform.position = new Vector3(0, 0, -10);
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Grass;

        var tex = new Texture2D(4, 4);
        var px = new Color[16];
        for (int i = 0; i < 16; i++) px[i] = Color.white;
        tex.SetPixels(px); tex.Apply();
        tex.filterMode = FilterMode.Point;
        square = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);

        // 화면 밖 목적지를 가리키는 오른쪽 방향 삼각형
        var ttex = new Texture2D(32, 32, TextureFormat.RGBA32, false);
        var tpx = new Color[32 * 32];
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                tpx[y * 32 + x] = Mathf.Abs(y - 15.5f) <= (32 - x) * 0.5f ? Color.white : Color.clear;
        ttex.SetPixels(tpx); ttex.Apply();
        triangle = Sprite.Create(ttex, new Rect(0, 0, 32, 32), new Vector2(0.5f, 0.5f), 32f);

        // 아이템용 원 (v2.5)
        var ctex = new Texture2D(64, 64, TextureFormat.RGBA32, false);
        var cpx = new Color[64 * 64];
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(32, 32));
                cpx[y * 64 + x] = new Color(1, 1, 1, Mathf.Clamp01(31f - d));
            }
        ctex.SetPixels(cpx); ctex.Apply();
        circle = Sprite.Create(ctex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 64f);
        clockIcon = MakeIcon(ClockPixel);
        helmetIcon = MakeIcon(HelmetPixel);
        shoeIcon = MakeIcon(ShoePixel);
        stickSprite = MakeIcon(StickPixel, 128);
        knobSprite = MakeIcon(KnobPixel);
        var wtex = new Texture2D(4, 4); var wpx = new Color[16]; for (int i = 0; i < 16; i++) wpx[i] = Color.white;
        wtex.SetPixels(wpx); wtex.Apply();
        whiteSprite = Sprite.Create(wtex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);

        var unlit = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
        if (unlit != null) spriteMat = new Material(unlit);

        // 웹(WebGL) 빌드에서는 OS 글꼴을 쓸 수 없으므로 Resources/GameFont.ttf(한글 포함)를 먼저 사용
        font = Resources.Load<Font>("GameFont");
        if (font == null) font = Font.CreateDynamicFontFromOSFont(new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Arial" }, 32);
        if (spriteMat == null) EnsureGlobalLight();

        // 11강: 더미 광고와 광고 횟수 기록. 씬에 미리 넣어 두었으면 그것을 쓰고, 없으면 여기서 만든다
        if (FindFirstObjectByType<DummyAds>() == null) new GameObject("DummyAds").AddComponent<DummyAds>();
        if (FindFirstObjectByType<AdStats>() == null) new GameObject("AdStats").AddComponent<AdStats>();
        DummyAds.labelFont = font;    // 광고 화면 글자도 한글 글꼴로 (웹 빌드에서 네모로 깨지지 않게)
        // 13강: 더미 결제 모듈. 씬에 없으면 만들고 Db Url은 랭킹과 같은 주소
        DummyIAP iap = FindFirstObjectByType<DummyIAP>();
        if (iap == null) iap = new GameObject("DummyIAP").AddComponent<DummyIAP>();
        if (string.IsNullOrEmpty(iap.dbUrl)) iap.dbUrl = FirebaseUrl;
        DummyIAP.labelFont = font;
        // 네트워크 14강: 데이터 추적 모듈. 씬에 없으면 만들고 Db Url은 같은 주소
        DummyAnalytics da = FindFirstObjectByType<DummyAnalytics>();
        if (da == null) da = new GameObject("DummyAnalytics").AddComponent<DummyAnalytics>();
        if (string.IsNullOrEmpty(da.dbUrl)) da.dbUrl = FirebaseUrl;

        invClock = PlayerPrefs.GetInt("InvClock", 0);     // 가지고 있는 아이템 (v2.5)
        invHelmet = PlayerPrefs.GetInt("InvHelmet", 0);
        invShoe = PlayerPrefs.GetInt("InvShoe", 0);
        LoadArt();
        BuildWorld();
        BuildUI();
        verText.transform.SetAsLastSibling(); // 시작, 결과 화면보다 위에 그려지게
        ShowLogin();                          // 항상 로그인 화면부터 (강의노트 실습 5의 Login 씬 역할)
    }

    // URP 2D에서 Unlit 셰이더가 빌드에 빠졌을 때 스프라이트가 어둡게 보이지 않도록 전역 2D 조명을 하나 만든다.
    // (Built-in 파이프라인이면 Light2D 타입이 없으므로 아무것도 하지 않음)
    void EnsureGlobalLight()
    {
        var lightType = System.Type.GetType("UnityEngine.Rendering.Universal.Light2D, Unity.RenderPipelines.Universal.Runtime");
        if (lightType == null) return;
        if (Object.FindAnyObjectByType(lightType) != null) return;
        var go = new GameObject("Global Light 2D");
        var light = go.AddComponent(lightType);
        var prop = lightType.GetProperty("lightType");
        if (prop != null && prop.CanWrite)
            prop.SetValue(light, System.Enum.Parse(prop.PropertyType, "Global"));
    }

    // ================= 월드 =================
    Box MakeBox(string name, Vector2 pos, Vector2 size, Color c, int order)
    {
        var go = new GameObject(name);
        go.transform.position = pos;
        go.transform.localScale = new Vector3(size.x, size.y, 1);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = square;
        sr.color = c;
        sr.sortingOrder = order;
        if (spriteMat != null) sr.sharedMaterial = spriteMat;
        return new Box { t = go.transform, sr = sr, size = size };
    }

    // ================= 그림 =================
    Sprite Art(string name)
    {
        var tex = Resources.Load<Texture2D>("Art/" + name);
        if (tex == null) return null;
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;
        return Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
    }

    void LoadArt()
    {
        var hs = new List<Sprite>();
        foreach (var n in new[] { "house_red", "house_teal", "house_navy" }) { var sp = Art(n); if (sp != null) hs.Add(sp); }
        artHouse = hs.ToArray();
        artCar = Art("car");
        artMoto = Art("moto");
        artTruck = Art("truck");
        artCourier = Art("courier");
    }

    // 사각형 대신 그림을 입힌다. 그림이 원래 칸 크기에 꼭 맞게 늘이고, 색은 흰색(원래 그림 색 그대로)
    void ApplyArt(Box b, Sprite sp)
    {
        if (sp == null) return;
        b.sr.sprite = sp;
        b.sr.color = Color.white;
        var sz = sp.bounds.size;
        b.t.localScale = new Vector3(b.size.x / sz.x, b.size.y / sz.y, 1);
    }

    // ================= 아이템 그림 (64x64 텍스처에 도형을 겹쳐 그림) =================
    static float Clamp01(float v) { return Mathf.Clamp01(v); }
    static float Disc(float x, float y, float cx, float cy, float r) { return Clamp01(r - Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) + 0.5f); }
    static float Ell(float x, float y, float cx, float cy, float rx, float ry)
    {
        float d = Mathf.Sqrt((x - cx) * (x - cx) / (rx * rx) + (y - cy) * (y - cy) / (ry * ry));
        return Clamp01((1f - d) * Mathf.Min(rx, ry) + 0.5f);
    }
    static float Seg(float x, float y, float ax, float ay, float bx, float by, float w)
    {
        float vx = bx - ax, vy = by - ay;
        float t = Clamp01(((x - ax) * vx + (y - ay) * vy) / (vx * vx + vy * vy));
        float dx = x - ax - vx * t, dy = y - ay - vy * t;
        return Clamp01(w - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
    }
    static float Box01(float x, float y, float x0, float y0, float x1, float y1) { return Clamp01(Mathf.Min(Mathf.Min(x - x0, x1 - x), Mathf.Min(y - y0, y1 - y)) + 0.5f); }
    static Color Mix(Color c, Color l, float a) { return Color.Lerp(c, l, a); }
    static readonly Color IconDark = new Color(0.17f, 0.18f, 0.26f, 1f);

    // 자명종 시계
    static Color ClockPixel(float x, float y)
    {
        Color c = Color.clear;
        c = Mix(c, IconDark, Seg(x, y, 20, 10, 15, 4, 2.5f));
        c = Mix(c, IconDark, Seg(x, y, 44, 10, 49, 4, 2.5f));
        c = Mix(c, IconDark, Disc(x, y, 15, 51, 9));
        c = Mix(c, IconDark, Disc(x, y, 49, 51, 9));
        c = Mix(c, IconDark, Disc(x, y, 32, 29, 26));
        c = Mix(c, new Color(1f, 0.97f, 0.88f, 1f), Disc(x, y, 32, 29, 21));
        for (int a = 0; a < 4; a++)
        {
            float ang = a * Mathf.PI / 2f;
            c = Mix(c, IconDark, Disc(x, y, 32 + 16 * Mathf.Cos(ang), 29 + 16 * Mathf.Sin(ang), 2));
        }
        c = Mix(c, IconDark, Seg(x, y, 32, 29, 32, 43, 2));
        c = Mix(c, IconDark, Seg(x, y, 32, 29, 41, 29, 2));
        c = Mix(c, new Color(0.9f, 0.28f, 0.3f, 1f), Disc(x, y, 32, 29, 3));
        return c;
    }

    // 무적 헬멧
    static Color HelmetPixel(float x, float y)
    {
        Color c = Color.clear;
        c = Mix(c, IconDark, Ell(x, y, 32, 24, 29, 29) * Clamp01(y - 17 + 0.5f));
        c = Mix(c, new Color(0.23f, 0.48f, 0.84f, 1f), Ell(x, y, 32, 24, 26, 26) * Clamp01(y - 20 + 0.5f));
        c = Mix(c, Color.white, Ell(x, y, 32, 24, 26, 26) * Box01(x, y, 27, 20, 37, 60));
        c = Mix(c, IconDark, Box01(x, y, 2, 12, 62, 24));
        c = Mix(c, new Color(0.16f, 0.36f, 0.66f, 1f), Box01(x, y, 5, 15, 59, 21));
        c = Mix(c, Color.white, Ell(x, y, 18, 38, 5, 3) * 0.6f);
        return c;
    }

    // 점이 다각형 안에 있는가
    static bool InPoly(float x, float y, float[] P)
    {
        bool c = false; int n = P.Length / 2;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            float xi = P[i * 2], yi = P[i * 2 + 1], xj = P[j * 2], yj = P[j * 2 + 1];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) c = !c;
        }
        return c;
    }
    static float Outline(float x, float y, float[] P, float w)
    {
        float m = 0f; int n = P.Length / 2;
        for (int i = 0; i < n; i++) { int j = (i + 1) % n; m = Mathf.Max(m, Seg(x, y, P[i * 2], P[i * 2 + 1], P[j * 2], P[j * 2 + 1], w)); }
        return m;
    }
    static readonly float[] ShoeUpper = { 8, 16, 8, 42, 20, 46, 28, 38, 42, 32, 56, 28, 60, 16 };
    static readonly float[] ShoeBolt = { 28, 44, 19, 30, 26, 30, 21, 18, 36, 33, 29, 33, 34, 44 };
    static readonly float[] ShoeBoltIn = { 28, 41, 21.5f, 31, 27.5f, 31, 24, 22, 33, 32, 27, 32, 31, 41 };

    // 번개 신발
    static Color ShoePixel(float x, float y)
    {
        Color c = Color.clear;
        float upper = InPoly(x, y, ShoeUpper) ? 1f : 0f;
        c = Mix(c, IconDark, Mathf.Max(upper, Outline(x, y, ShoeUpper, 3)));
        c = Mix(c, new Color(0.9f, 0.33f, 0.24f, 1f), upper * Clamp01(Mathf.Min(x - 10.5f, y - 18.5f) + 0.5f));
        c = Mix(c, IconDark, Box01(x, y, 4, 8, 62, 17));
        c = Mix(c, Color.white, Box01(x, y, 7, 11, 59, 15));
        c = Mix(c, IconDark, Mathf.Max(InPoly(x, y, ShoeBolt) ? 1f : 0f, Outline(x, y, ShoeBolt, 2)));
        c = Mix(c, new Color(1f, 0.82f, 0.25f, 1f), InPoly(x, y, ShoeBoltIn) ? 1f : 0f);
        return c;
    }

    // 가상 스틱 바닥: 반투명 원 + 테두리 + 위아래양옆 화살표 (어느 쪽으로 밀면 되는지 보이게)
    static Color StickPixel(float x, float y)
    {
        const float cx = 64, cy = 64;
        Color w = new Color(1, 1, 1, 0.95f);
        Color c = new Color(1, 1, 1, 0);
        c = Mix(c, new Color(1, 1, 1, 0.18f), Disc(x, y, cx, cy, 60));
        c = Mix(c, w, Disc(x, y, cx, cy, 61) * (1f - Disc(x, y, cx, cy, 55)));
        for (int k = 0; k < 4; k++)
        {
            float a = k * Mathf.PI / 2f, ux = Mathf.Cos(a), uy = Mathf.Sin(a), px = -uy, py = ux;
            float tx = cx + ux * 46, ty = cy + uy * 46;
            float b1x = cx + ux * 36 + px * 10, b1y = cy + uy * 36 + py * 10;
            float b2x = cx + ux * 36 - px * 10, b2y = cy + uy * 36 - py * 10;
            c = Mix(c, w, Mathf.Max(Seg(x, y, b1x, b1y, tx, ty, 3), Seg(x, y, b2x, b2y, tx, ty, 3)));
        }
        return c;
    }

    // 가상 스틱 손잡이
    static Color KnobPixel(float x, float y)
    {
        Color b = new Color(0.23f, 0.48f, 0.84f, 1f);
        Color c = Color.clear;
        c = Mix(c, b, Disc(x, y, 32, 32, 30));
        c = Mix(c, new Color(1, 1, 1, 0.95f), Disc(x, y, 32, 32, 25));
        c = Mix(c, b, Disc(x, y, 32, 32, 10));
        return c;
    }

    Sprite MakeIcon(System.Func<float, float, Color> pixel, int size = 64)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                px[y * size + x] = pixel(x + 0.5f, y + 0.5f);
        tex.SetPixels(px); tex.Apply();
        tex.wrapMode = TextureWrapMode.Clamp;
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
    }

    Color PlayerTint { get { return artCourier != null ? Color.white : Blue; } }

    void BuildWorld()
    {
        foreach (float y in lanes) MakeBox("Road", new Vector2(0, y), new Vector2(MapHalfW * 2 + 4, RoadH), Road, 0);
        MakeBox("Sidewalk", new Vector2(0, SidewalkY), new Vector2(MapHalfW * 2 + 4, 1.2f), Hex("#C9CCD1"), 0);

        // 맵 전체 폭에 2.6 간격으로 집을 배치 (MapHalfW = 12이면 한 줄에 9채)
        foreach (float y in houseRows)
            for (float x = -MapHalfW + 1.4f; x <= MapHalfW - 1.4f + 0.01f; x += 2.6f)
            {
                // 배송지 표시용 테두리 (집 뒤에 깔리고, 배송지일 때만 켜짐)
                var glow = MakeBox("HouseGlow", new Vector2(x, y), new Vector2(1.3f + 0.24f, 1.0f + 0.24f), Yellow, 1).sr;
                glow.enabled = false;
                houseGlows.Add(glow);
                var h = MakeBox("House", new Vector2(x, y), new Vector2(1.3f, 1.0f), HouseCol, 2);
                if (HasHouseArt) ApplyArt(h, artHouse[Random.Range(0, artHouse.Length)]);
                houses.Add(h);
            }

        // 가운데 잔디를 건너는 골목길 (잔디밭은 못 걷고 여기로만 건넘)
        foreach (float x in CrossX)
        {
            MakeBox("Alley", new Vector2(x, (MidGrassBottom + MidGrassTop) / 2), new Vector2(CrossHalf * 2, MidGrassTop - MidGrassBottom + 0.02f), Hex("#C9CCD1"), 0);
            for (float yy = MidGrassBottom + 0.16f; yy < MidGrassTop - 0.1f; yy += 0.28f)   // 횡단보도 줄무늬
                MakeBox("AlleyStripe", new Vector2(x, yy), new Vector2(CrossHalf * 2 - 0.3f, 0.12f), new Color(1, 1, 1, 0.8f), 1);
        }

        // 잔디 가장자리 울타리: 잔디밭에는 못 들어간다는 걸 눈으로 알 수 있게 (골목길 자리는 비움)
        MakeFence(lanes[0] + RoadH / 2 + 0.08f, false);
        MakeFence(MidGrassTop - 0.08f, true);
        MakeFence(MidGrassBottom + 0.08f, true);
        MakeFence(SidewalkY - 0.68f, false);

        player = MakeBox("Player", new Vector2(0, SidewalkY), new Vector2(0.6f, 0.6f), Blue, 5);
        ApplyArt(player, artCourier);

        // 차선 가운데 점선
        foreach (float y in lanes)
            for (float x = -MapHalfW - 1.5f; x <= MapHalfW + 1.5f; x += 0.7f)
                MakeBox("LaneDash", new Vector2(x, y), new Vector2(0.32f, 0.05f), new Color(0.88f, 0.88f, 0.8f, 0.8f), 1);
        // 배송지마다 제한시간 막대, 마커, 화면 밖 화살표를 하나씩 준비
        for (int k = 0; k < MaxOrders; k++)
        {
            barBgs[k] = MakeBox("BarBg", Vector2.zero, new Vector2(1.3f, 0.18f), new Color(0, 0, 0, 0.6f), 7).sr;
            barFills[k] = MakeBox("BarFill", Vector2.zero, new Vector2(1.3f, 0.18f), Yellow, 8).sr;
            markers[k] = MakeBox("Marker", Vector2.zero, new Vector2(0.3f, 0.3f), Yellow, 8).sr;
            markers[k].transform.rotation = Quaternion.Euler(0, 0, 45);
            arrows[k] = MakeBox("Arrow", Vector2.zero, new Vector2(0.7f, 0.7f), Yellow, 9).sr;
            arrows[k].sprite = triangle;
            arrows[k].enabled = false;
            // 화살표 위에 남은 초 (시간이 모자랄 때만 보임)
            var lgo = new GameObject("ArrowCount");
            var tm = lgo.AddComponent<TextMesh>();
            tm.font = font; tm.fontSize = 56; tm.characterSize = 0.07f; tm.fontStyle = FontStyle.Bold;
            tm.anchor = TextAnchor.MiddleCenter; tm.alignment = TextAlignment.Center; tm.color = Red;
            var lmr = lgo.GetComponent<MeshRenderer>(); lmr.sharedMaterial = font.material; lmr.sortingOrder = 10;
            lmr.enabled = false;
            arrowLabels[k] = tm;
        }
    }

    void MakeFence(float y, bool gaps)
    {
        var xs = new List<float> { -MapHalfW - 2f };
        if (gaps) foreach (float c in CrossX) { xs.Add(c - CrossHalf); xs.Add(c + CrossHalf); }
        xs.Add(MapHalfW + 2f);
        Color fc = new Color(0.97f, 0.96f, 0.9f, 1f);
        for (int i = 0; i + 1 < xs.Count; i += 2)
        {
            float a = xs[i], b = xs[i + 1];
            MakeBox("FenceRail", new Vector2((a + b) / 2, y), new Vector2(b - a, 0.05f), fc, 1);
            for (float x = a + 0.1f; x < b; x += 0.4f)
                MakeBox("FencePost", new Vector2(x, y), new Vector2(0.07f, 0.2f), fc, 1);
        }
    }

    // 새 차는 바로 만들지 않고 줄을 세웠다가, 화면 밖 입구 자리가 비면 하나씩 들여보낸다
    // (화면 안에 갑자기 나타나거나 앞차에 바짝 붙어 나오지 않게)
    void SpawnCars(int type, int count)
    {
        for (int i = 0; i < count; i++) pendingCars.Add(type);
    }

    void TrySpawnPending()
    {
        for (int i = 0; i < pendingCars.Count; i++)
        {
            if (TrySpawnCar(pendingCars[i])) { pendingCars.RemoveAt(i); return; }   // 한 프레임에 한 대씩
        }
    }

    bool TrySpawnCar(int type)
    {
        Vector2 size; Color c; float speed;
        if (type == 0) { size = new Vector2(1.0f, 0.6f); c = Hex("#FF8A3D"); speed = Random.Range(1.6f, 2.3f); }       // 일반 자동차
        else if (type == 1) { size = new Vector2(0.6f, 0.35f); c = Hex("#222831"); speed = Random.Range(3.2f, 4.0f); } // 오토바이
        else { size = new Vector2(1.8f, 0.8f); c = Hex("#9C6ADE"); speed = Random.Range(1.1f, 1.4f); }                 // 트럭
        // 이 종류가 다닐 수 있는 차선 중 입구가 빈 곳
        var candidates = new List<int>();
        if (type == 1) candidates.Add(MotoLane);
        else for (int k = 0; k < lanes.Length; k++) if (k != MotoLane) candidates.Add(k);
        int start = Random.Range(0, candidates.Count);
        for (int n = 0; n < candidates.Count; n++)
        {
            int li = candidates[(start + n) % candidates.Count];
            float y = lanes[li];
            float dir = laneDir[li];
            float x = -dir * (carEdge - size.x / 2 - 0.05f);        // 차가 들어오는 쪽 화면 밖
            if (!LaneFree(y, x, size.x)) continue;
            // 같은 차선은 같은 속도: 뒤차가 앞차를 따라잡아 줄줄이 붙어 다니지 않게
            float laneSpeed = LaneSpeed(y);
            if (laneSpeed > 0f) speed = laneSpeed;
            var b = MakeBox("Car", new Vector2(x, y), size, c, 3);
            ApplyArt(b, type == 0 ? artCar : type == 1 ? artMoto : artTruck);
            b.sr.flipX = dir < 0; // 그림은 오른쪽을 보고 있으므로, 왼쪽으로 가는 차는 뒤집는다
            cars.Add(new Car { t = b.t, sr = b.sr, size = size, speed = speed * dir });
            return true;
        }
        return false;
    }

    // 남은 시간이 줄어들수록 장애물이 하나씩 더 등장
    // 오토바이는 전용 차선, 일반 차와 트럭은 나머지 차선을 번갈아 쓴다
    int LaneFor(int type, int n)
    {
        if (type == 1) return MotoLane;
        var others = new List<int>();
        for (int k = 0; k < lanes.Length; k++) if (k != MotoLane) others.Add(k);
        return others[n % others.Count];
    }

    bool LaneFree(float y, float x, float width)
    {
        foreach (var o in cars)
        {
            if (Mathf.Abs(o.t.position.y - y) > 0.01f) continue;
            float d = Mathf.Abs(o.t.position.x - x);
            d = Mathf.Min(d, carEdge * 2 - d);   // 맵 끝에서 반대편으로 넘어오는 차까지 고려
            if (d < (width + o.size.x) / 2 + SpawnGap) return false;
        }
        return true;
    }

    // 이 차선에 이미 있는 차의 속도 (없으면 0)
    float LaneSpeed(float y)
    {
        foreach (var o in cars) if (Mathf.Abs(o.t.position.y - y) < 0.01f) return Mathf.Abs(o.speed);
        return 0f;
    }

    // 잔디밭(집 줄)은 걸을 수 없음 (교수님 피드백: 집 쪽으로 피하지 말고 도로로만). 가운데 잔디는 골목길로만 건넘
    bool Blocked(Vector2 p)
    {
        const float half = 0.2f;   // 플레이어 판정 반 크기
        if (p.y + half <= MidGrassBottom || p.y - half >= MidGrassTop) return false;   // 도로, 인도
        return NearestCross(p.x, half) < 0;
    }

    // x가 골목길 안에 들어가면 그 골목길 번호, 아니면 -1
    int NearestCross(float x, float half)
    {
        for (int i = 0; i < CrossX.Length; i++) if (Mathf.Abs(x - CrossX[i]) <= CrossHalf - half) return i;
        return -1;
    }

    // 같은 차선에서 바로 앞에 있는 차 (없으면 null). 맵 끝에서 반대편으로 넘어가는 것도 고려
    Car CarAhead(Car c, float edge, out float gap)
    {
        Car best = null;
        gap = float.MaxValue;
        float dir = Mathf.Sign(c.speed);
        foreach (var o in cars)
        {
            if (o == c || Mathf.Abs(o.t.position.y - c.t.position.y) > 0.01f) continue;
            float d = (o.t.position.x - c.t.position.x) * dir;
            if (d < 0) d += edge * 2;
            float g = d - (c.size.x + o.size.x) / 2;
            if (g < gap) { gap = g; best = o; }
        }
        return best;
    }

    // 맵이 넓어진 만큼 차도 늘려서 화면당 차 밀도를 예전과 비슷하게 유지
    int CarDensity() { return Mathf.Max(1, Mathf.RoundToInt(MapHalfW / 4f)); }

    void OnStage(int s)
    {
        int n = CarDensity() + 1;   // v2.5: 단계마다 6대 → 4대 (차가 너무 많다는 피드백)
        if (s == 1) SpawnCars(0, n);
        else if (s == 2) SpawnCars(1, n);
        else SpawnCars(2, n);
    }

    float LimitFor(int s) { return s <= 1 ? 8f : (s == 2 ? 6.5f : 5f); }   // v2.5: 배송 제한시간 7/5/4 → 8/6.5/5초

    // ================= 로그인 (강의노트 실습 5) =================
    [System.Serializable]
    class AuthResponse { public string idToken, localId, refreshToken, id_token, user_id, refresh_token; }
    [System.Serializable]
    class ScoreData { public string name; public int score; }

    void ShowLogin()
    {
        playing = false;
        resultPanel.SetActive(false);
        startPanel.SetActive(false);
        loginStatus.text = "";
        loginPanel.SetActive(true);
    }

    // 게스트 로그인 버튼
    public void GuestLogin()
    {
        loginStatus.text = "로그인 중...";
        StartCoroutine(SignIn(true));
    }

    // 처음이면 새 손님 가입, 저장된 refreshToken이 있으면 같은 손님의 새 토큰을 받는다
    IEnumerator SignIn(bool goToMenu)
    {
        string saved = PlayerPrefs.GetString("refreshToken", "");
        string signUp = "https://identitytoolkit.googleapis.com/v1/accounts:signUp?key=" + ApiKey;
        string refresh = "https://securetoken.googleapis.com/v1/token?key=" + ApiKey;
        using (var req = saved == ""
            ? UnityWebRequest.Post(signUp, "{\"returnSecureToken\":true}", "application/json")
            : UnityWebRequest.Post(refresh, "grant_type=refresh_token&refresh_token=" + saved, "application/x-www-form-urlencoded"))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
            {
                // 저장된 증명서가 무효면 지우고, 다시 누르면 새 손님으로 가입된다
                PlayerPrefs.DeleteKey("refreshToken");
                Debug.LogWarning("로그인 실패: " + req.error + " " + req.downloadHandler.text);
                if (goToMenu) loginStatus.text = "로그인 실패. 다시 눌러 주세요\n(" + req.error + ")";
                yield break;
            }
            var r = JsonUtility.FromJson<AuthResponse>(req.downloadHandler.text);
            Uid = saved == "" ? r.localId : r.user_id;
            IdToken = saved == "" ? r.idToken : r.id_token;
            PlayerPrefs.SetString("refreshToken", saved == "" ? r.refreshToken : r.refresh_token);
            PlayerPrefs.Save();
            tokenTime = Time.realtimeSinceStartup;
            GuestName = "손님 " + Uid.Substring(0, 6);
        }
        // 결제 모듈 초기화: 서버에서 코인과 보유 상품을 읽어 온 뒤 상점 버튼을 연다 (실습 4)
        SetShopButtons(false);
        DummyIAP.OnChanged = RefreshShop;
        DummyIAP.Init(Uid, IdToken, OnShopReady);
        DummyAnalytics.Init(Uid, IdToken);   // 14강: 로그인한 뒤 한 번. session_start 자동 기록 (토큰을 새로 받으면 같은 세션을 이어 감)
        if (goToMenu) { loginPanel.SetActive(false); ShowStart(); }
    }

    // 로그아웃: 로그인 정보만 비우고 로그인 화면으로. refreshToken은 남아 있어 다시 누르면 같은 손님
    public void Logout()
    {
        Uid = ""; IdToken = ""; GuestName = "";
        SetShopButtons(false);
        ShowLogin();
    }

    // ================= 진행 =================
    void ShowStart()
    {
        playing = false;
        resultPanel.SetActive(false);
        userText.text = GuestName + " 로 로그인됨   " + GameVersion;
        shopStatus.text = "";
        RefreshShop();
        startBestText.text = "최고 기록  " + PlayerPrefs.GetInt(BestKey, 0);
        nameInput.text = PlayerPrefs.GetString("PlayerName", "");
        startPanel.SetActive(true);
        SetIme(true);   // 이름 칸에 한글 입력 가능
    }

    public void StartGame()
    {
        SetIme(false);  // 플레이 중에는 한글 입력을 꺼서 WASD가 먹히게
        playerName = CleanName(nameInput.text);
        if (playerName == "익명") playerName = GuestName; // 이름을 안 쓰면 손님 번호로 랭킹에 올라감
        PlayerPrefs.SetString("PlayerName", playerName);
        PlayerPrefs.Save();
        startPanel.SetActive(false);
        Restart();
    }

    // 브라우저 입력창(NameInput.jslib)에서 입력한 이름을 받는다
    public void OnNameEntered(string value)
    {
        string n = CleanName(value);
        nameInput.text = (n == "익명" && string.IsNullOrWhiteSpace(value)) ? "" : n;
    }

    // 이름 정리: 앞뒤 공백 제거, 따옴표·역슬래시·꺾쇠·제어 문자 제거, 최대 NameMax 글자, 비어 있으면 "익명"
    string CleanName(string raw)
    {
        var sb = new StringBuilder();
        foreach (char ch in (raw ?? "").Trim())
            if (!char.IsControl(ch) && ch != '"' && ch != '\\' && ch != '<' && ch != '>') sb.Append(ch);
        string n = sb.ToString().Trim();
        if (n.Length > NameMax) n = n.Substring(0, NameMax);
        return n.Length == 0 ? "익명" : n;
    }

    // ================= 상점 (13강) =================
    void OnShopReady() { SetShopButtons(true); RefreshShop(); }

    void SetShopButtons(bool on)
    {
        if (coinBuyButton != null) coinBuyButton.interactable = on;
        if (noAdsBuyButton != null) noAdsBuyButton.interactable = on;
        if (clockBuyButton != null) clockBuyButton.interactable = on;
        if (helmetBuyButton != null) helmetBuyButton.interactable = on;
        if (shoeBuyButton != null) shoeBuyButton.interactable = on;
    }

    // 코인, 상품 이름과 가격을 모듈에서 받아 표시 (가격을 코드에 적지 않음)
    void RefreshShop()
    {
        if (coinText == null) return;
        if (!DummyIAP.IsReady) { coinText.text = "코인 불러오는 중..."; return; }
        DummyProduct coin = DummyIAP.GetProduct("coin_100"), noAds = DummyIAP.GetProduct("no_ads");
        coinText.text = "코인 " + DummyIAP.Coins + "   ·   보관함: 시계 " + invClock + ", 헬멧 " + invHelmet + ", 신발 " + invShoe;
        if (coin != null) coinBuyText.text = coin.title + "\n" + coin.price;
        if (noAds != null) noAdsBuyText.text = DummyIAP.IsOwned("no_ads") ? "광고 제거\n구매 완료" : noAds.title + "\n" + noAds.price;
    }

    public void BuyCoins() { DummyIAP.Buy("coin_100", OnPurchase); }
    public void BuyNoAds() { DummyIAP.Buy("no_ads", OnPurchase); }

    // 결제가 끝나면 모듈이 부름. 결과 다섯 가지를 나눠서 안내 (실습 4, 6, 7)
    void OnPurchase(PurchaseResult result)
    {
        DummyAnalytics.Log("purchase", "product", result.productId, "state", result.state.ToString());   // 14강: 성공뿐 아니라 취소, 실패도
        switch (result.state)
        {
            case PurchaseState.Success: shopStatus.text = "구매 완료"; break;
            case PurchaseState.Pending: shopStatus.text = "결제 대기 중. 완료되면 코인이 들어와요"; break;
            case PurchaseState.AlreadyOwned: shopStatus.text = "이미 산 상품이에요"; break;
            case PurchaseState.Cancelled: shopStatus.text = "구매를 취소했어요"; break;
            default: shopStatus.text = "구매 안 됨: " + result.message; break;   // 결제 실패, 초기화 전 등
        }
        RefreshShop();
    }

    // ================= 아이템 상점과 보관함 (v2.5) =================
    // 코인 20개로 시계나 무적 헬멧을 산다. 서버에서 코인을 깎은 뒤에만 보관함에 넣는다
    public void BuyClock() { BuyItem(0); }
    public void BuyHelmet() { BuyItem(1); }
    public void BuyShoe() { BuyItem(2); }

    void BuyItem(int type)
    {
        if (spending) return;
        if (!DummyIAP.IsReady || DummyIAP.Coins < ItemPrice) { shopStatus.text = "코인이 모자라요 (" + ItemPrice + "개 필요)"; return; }
        spending = true;
        DummyIAP.Spend(ItemPrice, ok =>
        {
            spending = false;
            if (!ok) { shopStatus.text = "구매 안 됨: 코인 저장 실패"; return; }
            DummyAnalytics.Log("coin_spend", "amount", ItemPrice, "where", ItemKeys[type]);   // 14강: 코인을 어느 아이템에 쓰는가
            AddItem(type, 1);
            shopStatus.text = ItemNames[type] + " 1개를 샀어요. 플레이 중 " + (type + 1) + "번 키로 사용";
            RefreshShop();
        });
    }

    void AddItem(int type, int n)
    {
        if (type == 0) { invClock += n; PlayerPrefs.SetInt("InvClock", invClock); }
        else if (type == 1) { invHelmet += n; PlayerPrefs.SetInt("InvHelmet", invHelmet); }
        else { invShoe += n; PlayerPrefs.SetInt("InvShoe", invShoe); }
        PlayerPrefs.Save();
    }

    int Inv(int type) { return type == 0 ? invClock : (type == 1 ? invHelmet : invShoe); }

    // 플레이 중 아이템 사용 (1번 시계, 2번 헬멧, 3번 신발). 효과가 남아 있는 동안은 같은 아이템을 다시 못 씀
    public void UseClock() { UseItem(0); }
    public void UseHelmet() { UseItem(1); }
    public void UseShoe() { UseItem(2); }

    void UseItem(int type)
    {
        if (!playing || Inv(type) <= 0) return;
        if (type == 1 && invincibleTimer > 0) return;
        if (type == 2 && speedTimer > 0) return;
        AddItem(type, -1);
        DummyAnalytics.Log("item_use", "item", ItemKeys[type], "time_left", Mathf.CeilToInt(timeLeft));   // 14강: 어떤 아이템을 언제 쓰는가
        Play(sItem);
        if (type == 0) { timeLeft += ClockBonus; bonusTimer = 1.2f; }   // 타이머 옆에 '+5초'
        else if (type == 1) invincibleTimer = HelmetTime;               // 남은 초는 아이템 칸 위에 표시
        else speedTimer = ShoeTime;
    }

    // 아이템 칸을 누른 순간 / 뗀 순간. 짧게 누르면 사용, 꾹 누르면(0.4초) 설명만 보여 줌
    void SlotDown(int i) { pressSlot = i; pressTime = Time.unscaledTime; tipShown = false; }
    void SlotUp(int i)
    {
        if (pressSlot == i && !tipShown) UseItem(i);
        pressSlot = -1; tipShown = false;
        if (tipPanel != null) tipPanel.SetActive(false);
    }

    // 다시 하기 (11강 실습 2, 4, 14): 조건을 모두 만족할 때만 전면 광고를 띄우고, 닫히면 Restart
    public void RestartWithAd()
    {
        playCount++;
        bool enoughPlays = playCount >= 2;                                       // 첫 판 뒤에는 띄우지 않음
        bool enoughTime = Time.realtimeSinceStartup - lastAdTime > adCooldown;   // 마지막 광고 뒤 일정 시간
        bool noAds = DummyIAP.IsOwned("no_ads");                                  // 광고 제거를 샀으면 전면 광고 없음 (13강 실습 8)
        if (!noAds && enoughPlays && enoughTime && DummyAds.Instance.IsInterstitialReady())
        {
            lastAdTime = Time.realtimeSinceStartup;
            AdStats.Instance.Count("interstitial");
            DummyAnalytics.Log("ad_show", "kind", "interstitial");   // 14강
            DummyAds.Instance.ShowInterstitial(Restart);   // 괄호 없음: 광고가 닫히면 부를 함수를 넘김
        }
        else Restart();                                    // 광고가 없거나 조건이 안 맞으면 바로 다음 판
    }

    // 보상형 광고 (11강 실습 6): 버튼을 눌렀을 때만 시작
    // v2.5: 점수 2배 대신 '아이템 1개(다음 판에 들고 시작)' 또는 '코인 받기'
    public void WatchAdForItem() { WatchAdFor(0); }
    public void WatchAdForCoins() { WatchAdFor(1); }

    void WatchAdFor(int kind)
    {
        if (doubled) return;
        rewardKind = kind;
        DummyAnalytics.Log("ad_show", "kind", "rewarded");   // 14강
        DummyAds.Instance.ShowRewarded(OnRewardClosed);
    }

    void OnRewardClosed(bool earned)
    {
        if (!earned || doubled) return;   // 중간에 닫았으면 보상 없음, 두 번 오면 한 번만
        DummyAnalytics.Log("ad_reward", "reward", rewardKind == 0 ? "item" : "coins");   // 14강: 끝까지 본 경우만
        doubled = true;
        doubleButton.SetActive(false);    // 한 판에 한 번만
        coinDoubleButton.SetActive(false);
        AdStats.Instance.Count("rewarded");
        if (rewardKind == 0)
        {
            int type = Random.Range(0, 3);
            AddItem(type, 1);
            resultText.text += "\n광고 보상: " + ItemNames[type] + " 1개 (다음 판에 사용)";
        }
        else
        {
            DummyIAP.Earn(AdCoins, ok => { if (ok) resultText.text += "\n광고 보상: 코인 " + AdCoins + "개"; });
        }
    }

    // 결과 화면에서 메인(시작 화면, 상점)으로
    public void GoMain() { ShowStart(); }

    void Restart()
    {
        doubled = false;
        foreach (var c in cars) Destroy(c.t.gameObject);
        cars.Clear();
        pendingCars.Clear();
        score = success = fail = combo = maxCombo = 0;
        urgentDone = itemsGot = 0;
        ClearItems();
        itemTimer = ItemFirst;
        invincibleTimer = shakeTimer = graceTimer = speedTimer = bonusTimer = 0f;
        pressSlot = -1; if (tipPanel != null) tipPanel.SetActive(false);
        stage = 0;
        timeLeft = GameTime;
        stunTimer = 0;
        player.t.position = new Vector2(0, SidewalkY);
        player.t.rotation = Quaternion.identity;
        orders.Clear();
        lastHouse = -1;
        AddOrder();
        resultPanel.SetActive(false);
        SetIme(false);
        playing = true;
        DummyAnalytics.Log("game_start");   // 14강
    }

    // ================= 효과음 =================
    // 소리 파일 없이 사인파로 짧은 소리를 만든다
    void SetupSounds()
    {
        sfx = gameObject.AddComponent<AudioSource>();
        sfx.playOnAwake = false;
        sDeliver = Tone("deliver", new[] { 988f, 1319f }, 0.07f, 0.35f);             // 띵딩
        sComboUp = Tone("comboUp", new[] { 784f, 988f, 1175f, 1568f }, 0.07f, 0.35f); // 콤보 단계 상승
        sFail = Tone("fail", new[] { 440f, 330f }, 0.12f, 0.3f);                       // 시간 초과
        sEnd = Tone("end", new[] { 523f, 659f, 784f, 1047f }, 0.12f, 0.3f);            // 게임 종료
        sHit = Thud("hit", 0.25f, 0.6f);                                               // 쿵
        sItem = Tone("item", new[] { 1047f, 1319f, 1568f }, 0.06f, 0.35f);             // 아이템 획득 (v2.5)
    }

    AudioClip Tone(string name, float[] notes, float noteLen, float vol)
    {
        const int rate = 44100;
        int per = (int)(rate * noteLen);
        var data = new float[per * notes.Length];
        for (int n = 0; n < notes.Length; n++)
            for (int i = 0; i < per; i++)
            {
                float t = (float)i / rate;
                float env = Mathf.Min(1f, i / (rate * 0.005f)) * (1f - (float)i / per); // 짧게 올라갔다가 줄어듦
                data[n * per + i] = Mathf.Sin(2 * Mathf.PI * notes[n] * t) * env * vol;
            }
        var clip = AudioClip.Create(name, data.Length, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    AudioClip Thud(string name, float len, float vol)
    {
        const int rate = 44100;
        int count = (int)(rate * len);
        var data = new float[count];
        float phase = 0f;
        for (int i = 0; i < count; i++)
        {
            float k = (float)i / count;
            phase += 2 * Mathf.PI * Mathf.Lerp(160f, 50f, k) / rate;                 // 낮아지는 음
            float noise = (Random.value * 2f - 1f) * (1f - k) * 0.4f;                // 부딪히는 잡음
            data[i] = (Mathf.Sin(phase) + noise) * (1f - k) * (1f - k) * vol;
        }
        var clip = AudioClip.Create(name, count, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    void Play(AudioClip c) { if (sfx != null && c != null) sfx.PlayOneShot(c); }

    bool HasOrder(int house)
    {
        foreach (var o in orders) if (o.house == house) return true;
        return false;
    }

    // 새 배송지 추가. 맵이 넓어서, 제한시간 안에 갈 수 있는 거리의 집만 후보로 고른다
    void AddOrder()
    {
        if (orders.Count >= MaxOrders) return;
        // 급배송: 20초 이후, 동시에 하나까지만. 제한시간은 짧고 점수는 2배 (v2.5)
        bool urgent = stage >= 2 && !HasUrgent() && Random.value < UrgentChance;
        float limit = LimitFor(Mathf.Max(stage, 1)) * (urgent ? UrgentLimit : 1f);
        float reach = limit * PlayerSpeed * 0.7f;
        Vector2 pp = player.t.position;
        var cand = new List<int>();
        int nearest = -1;
        float nearestDist = float.MaxValue;
        for (int i = 0; i < houses.Count; i++)
        {
            if (i == lastHouse || HasOrder(i)) continue;
            float d = Vector2.Distance(pp, houses[i].t.position);
            if (d <= reach) cand.Add(i);
            if (d < nearestDist) { nearestDist = d; nearest = i; }
        }
        if (cand.Count == 0)
        {
            if (nearest < 0) return;
            cand.Add(nearest);
        }
        int pick = cand[Random.Range(0, cand.Count)];
        orders.Add(new Order { house = pick, timer = limit, limit = limit, urgent = urgent });
        if (urgent) ShowPopup(houses[pick].t.position + new Vector3(0, 1.4f, 0), "급배송!", Red);
    }

    bool HasUrgent()
    {
        foreach (var o in orders) if (o.urgent) return true;
        return false;
    }

    // 배송 가능한 거리 안에 있는 배송지 번호 (없으면 -1)
    int DeliverableOrder()
    {
        if (!playing || stunTimer > 0) return -1;
        int best = -1;
        float bestDist = DeliverRange;
        for (int i = 0; i < orders.Count; i++)
        {
            float d = Vector2.Distance(player.t.position, houses[orders[i].house].t.position);
            if (d <= bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    bool CanDeliver() { return DeliverableOrder() >= 0; }

    // 남은 시간이 가장 적은 배송지 번호
    int MostUrgentOrder()
    {
        int best = -1;
        for (int i = 0; i < orders.Count; i++)
            if (best < 0 || orders[i].timer < orders[best].timer) best = i;
        return best;
    }

    public void TryDeliver()
    {
        int i = DeliverableOrder();
        if (i < 0) return;
        combo++;
        maxCombo = Mathf.Max(maxCombo, combo);
        success++;
        bool urgent = orders[i].urgent;
        int gain = Mathf.RoundToInt(100 * ComboMultiplier() * (urgent ? 2f : 1f));   // 급배송은 2배
        score += gain;
        if (urgent) urgentDone++;
        Play(combo == 5 || combo == 10 ? sComboUp : sDeliver);
        Vector3 hp = houses[orders[i].house].t.position;
        ShowPopup(hp + new Vector3(0, 1.2f, 0), (urgent ? "급배송 " : "") + "+" + gain, urgent ? Orange : Yellow);
        if (combo == 5 || combo == 10) ShowPopup(player.t.position + new Vector3(0, 0.9f, 0), "콤보 x" + ComboMultiplier().ToString("0.#") + "!", Yellow);
        lastHouse = orders[i].house;
        orders.RemoveAt(i);
        if (orders.Count == 0) AddOrder();
    }

    // 콤보 단계 배율: 1~4콤보 x1, 5~9콤보 x1.5, 10콤보 이상 x2
    float ComboMultiplier()
    {
        if (combo >= 10) return 2f;
        if (combo >= 5) return 1.5f;
        return 1f;
    }

    void FailOrder(int i)
    {
        if (i < 0 || i >= orders.Count) return;
        fail++;
        combo = 0;
        lastHouse = orders[i].house;
        orders.RemoveAt(i);
        if (orders.Count == 0) AddOrder();
    }

    void Update()
    {
        if (!playing)
        {
            if (Time.timeScale == 0f) return;   // 광고가 떠 있는 동안에는 키 입력 무시
            // 이름 입력 중에 R을 쳐도 게임이 시작되지 않게
            if (RestartKey() && !loginPanel.activeSelf && (nameInput == null || !nameInput.isFocused))
            {
                if (resultPanel.activeSelf) RestartWithAd(); else StartGame();
            }
            return;
        }

        float dt = Time.deltaTime;
        timeLeft -= dt;
        float elapsed = GameTime - timeLeft;
        int s = elapsed < 20f ? 1 : (elapsed < 40f ? 2 : 3);
        if (s != stage) { stage = s; OnStage(s); }

        // 자동차 이동
        // 차가 넘어가는 경계는 항상 화면 밖 (화면이 넓으면 더 바깥)
        float camXNow = cam != null ? cam.transform.position.x : 0f;
        carEdge = Mathf.Max(MapHalfW, Mathf.Abs(camXNow) + viewHalf) + 2.5f;
        float edge = carEdge;
        TrySpawnPending();
        foreach (var c in cars)
        {
            // 앞차에 가까우면 앞차보다 빨리 가지 않는다 (추월하거나 겹치지 않게)
            float speed = c.speed;
            float gap;
            var ahead = CarAhead(c, edge, out gap);
            if (ahead != null && gap < CarGap)
                speed = Mathf.Sign(c.speed) * Mathf.Min(Mathf.Abs(c.speed), Mathf.Abs(ahead.speed)) * Mathf.Max(0.3f, Mathf.Clamp01(gap / CarGap));   // 완전히 멈춰서 길이 막히지 않게
            var p = c.t.position;
            p.x += speed * dt;
            if (p.x > edge) p.x = -edge;
            if (p.x < -edge) p.x = edge;
            c.t.position = p;
        }

        // 아이템 (v2.5)
        if (invincibleTimer > 0) invincibleTimer -= dt;
        if (graceTimer > 0) graceTimer -= dt;
        if (speedTimer > 0) speedTimer -= dt;
        UpdateItems(dt);

        // 플레이어 이동과 충돌
        if (stunTimer > 0) stunTimer -= dt;
        bool stunned = stunTimer > 0;   // 기절 중에도 천천히 움직일 수 있지만 배송은 못 함
        {
            bool safe = invincibleTimer > 0 || graceTimer > 0;
            if (stunned) player.sr.color = Mathf.Repeat(Time.time * 10f, 1f) < 0.5f ? Red : PlayerTint;
            else if (safe) player.sr.color = Mathf.Repeat(Time.time * 8f, 1f) < 0.5f ? new Color(0.6f, 0.85f, 1f, 0.6f) : PlayerTint;   // 무적이면 깜빡임
            else if (speedTimer > 0) player.sr.color = Color.Lerp(PlayerTint, Yellow, 0.5f + 0.3f * Mathf.Sin(Time.time * 20f));   // 신발: 노랗게 번쩍
            else player.sr.color = PlayerTint;
            float moveMul = (stunned ? StunMoveMul : 1f) * (speedTimer > 0 ? ShoeMul : 1f);
            Vector2 old = player.t.position;
            Vector2 mv = ReadMove();
            Vector2 p = old + mv * PlayerSpeed * moveMul * dt;
            p.x = Mathf.Clamp(p.x, -MapHalfW + 0.3f, MapHalfW - 0.3f);
            p.y = Mathf.Clamp(p.y, SidewalkY - 0.4f, lanes[0] + RoadH / 2 - 0.2f);   // 맨 위 도로까지만 (위쪽 잔디 X)
            // 가로, 세로를 따로 움직여서 잔디에 막히면 그 방향만 멈춤
            bool stuck = Blocked(old);   // 혹시 이미 잔디 안에 있으면 막지 않고 빠져나오게
            Vector2 nx = new Vector2(p.x, old.y);
            if (!stuck && Blocked(nx)) nx.x = old.x;
            Vector2 ny = new Vector2(nx.x, p.y);
            if (!stuck && Blocked(ny))
            {
                ny.y = nx.y;
                // 위아래로 가려는데 막혔으면 가까운 골목길 쪽으로 살짝 당겨 줌 (들어가기 쉽게)
                if (Mathf.Abs(mv.y) > 0.3f)
                {
                    float best = 99f;
                    foreach (float cxp in CrossX) if (Mathf.Abs(cxp - ny.x) < Mathf.Abs(best - ny.x)) best = cxp;
                    if (Mathf.Abs(best - ny.x) < 1.0f) ny.x = Mathf.MoveTowards(ny.x, best, PlayerSpeed * dt);
                }
            }
            player.t.position = ny;

            // 움직이는 방향을 바라보게 회전 (그림은 위쪽이 앞)
            if (mv.sqrMagnitude > 0.01f)
            {
                float target = Mathf.Atan2(mv.y, mv.x) * Mathf.Rad2Deg - 90f;
                float cur = player.t.eulerAngles.z;
                player.t.rotation = Quaternion.Euler(0, 0, Mathf.MoveTowardsAngle(cur, target, 900f * dt));
            }

            foreach (var c in cars)
            {
                if (stunned || invincibleTimer > 0 || graceTimer > 0) break;    // 무적 헬멧, 또는 부딪힌 직후 잠깐 무적
                if (Overlap(player, c))
                {
                    stunTimer = StunTime;          // 1초 기절
                    graceTimer = StunTime + HitGrace;   // 기절이 끝나고 0.5초 더 무적 (연속 기절 방지)
                    shakeTimer = 0.3f;             // 화면 흔들림
                    Play(sHit);
                    ShowPopup(player.t.position + new Vector3(0, 0.9f, 0), "쿵! 택배 -1", Red);
                    FailOrder(MostUrgentOrder());  // 가장 급한 택배 1개를 잃음
                    break;
                }
            }
        }

        // 배송지는 게임이 자동으로 정해 준다. 플레이어는 이동해서 배송 버튼만 누르면 된다.
        if (DeliverKey()) TryDeliver();
        if (ItemKey(1)) UseClock();      // 숫자 1: 시계 +5초
        if (ItemKey(2)) UseHelmet();     // 숫자 2: 무적 헬멧
        if (ItemKey(3)) UseShoe();       // 숫자 3: 번개 신발

        // 배송 제한시간 (배송지마다 따로 흐름)
        for (int i = orders.Count - 1; i >= 0; i--)
        {
            orders[i].timer -= dt;
            if (orders[i].timer <= 0)
            {
                Play(sFail);
                ShowPopup(houses[orders[i].house].t.position + new Vector3(0, 1.2f, 0), "늦었다!", Red);
                FailOrder(i);
            }
        }

        // 진행 중인 배송의 시간이 절반 남으면 다음 배송지 등장 (최대 MaxOrders곳)
        if (orders.Count < MaxOrders)
        {
            foreach (var o in orders)
            {
                if (o.timer <= o.limit * 0.5f) { AddOrder(); break; }
            }
        }

        UpdateVisuals();

        if (timeLeft <= 0) { timeLeft = 0; EndGame(); }
    }

    // ================= 아이템 (v2.5) =================
    // 길(차선)이나 인도 위에 시계나 무적 헬멧이 하나씩 나타난다. 차 사이에 놓이기도 해서 '아슬아슬'
    void UpdateItems(float dt)
    {
        itemTimer -= dt;
        if (itemTimer <= 0f && items.Count == 0)
        {
            itemTimer = ItemEvery;
            SpawnItem(stage >= 2 ? Random.Range(0, 3) : (Random.value < 0.5f ? 0 : 2));   // 헬멧은 오토바이가 나오는 20초 이후부터
        }
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var it = items[i];
            it.life -= dt;
            float bob = 1f + 0.08f * Mathf.Sin(Time.time * 6f);
            it.t.localScale = new Vector3(0.85f * bob, 0.85f * bob, 1f);
            it.sr.enabled = it.life > 2f || Mathf.Repeat(Time.time * 6f, 1f) < 0.6f;   // 사라지기 2초 전부터 깜빡임
            if (stunTimer <= 0 && Vector2.Distance(player.t.position, it.t.position) < 0.6f) { PickItem(it); RemoveItem(i); continue; }
            if (it.life <= 0f) RemoveItem(i);
        }
    }

    void SpawnItem(int type)
    {
        float viewX = cam != null ? cam.transform.position.x : 0f;
        float x = Mathf.Clamp(viewX + Random.Range(-viewHalf + 1f, viewHalf - 1f), -MapHalfW + 1f, MapHalfW - 1f);   // 지금 화면 안에
        float[] rows = { lanes[0], lanes[1], lanes[2], SidewalkY };
        float y = rows[Random.Range(0, rows.Length)];
        var go = new GameObject("Item" + type);
        go.transform.position = new Vector3(x, y, 0f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = type == 0 ? clockIcon : (type == 1 ? helmetIcon : shoeIcon);
        sr.color = Color.white;
        sr.sortingOrder = 6;
        if (spriteMat != null) sr.sharedMaterial = spriteMat;
        // 바닥에 동그란 그림자 (아이템이 눈에 띄게)
        var glowGo = new GameObject("ItemGlow");
        glowGo.transform.SetParent(go.transform, false);
        glowGo.transform.localScale = new Vector3(1.25f, 1.25f, 1f);
        var gsr = glowGo.AddComponent<SpriteRenderer>();
        gsr.sprite = circle; gsr.color = new Color(1f, 0.85f, 0.2f, 0.45f); gsr.sortingOrder = 5;
        if (spriteMat != null) gsr.sharedMaterial = spriteMat;
        items.Add(new Item { t = go.transform, sr = sr, type = type, life = ItemLife });
    }

    void PickItem(Item it)
    {
        // 먹으면 바로 쓰지 않고 아이템 칸에 넣음. 원할 때 1번(시계), 2번(헬멧) 키로 사용
        itemsGot++;
        Play(sItem);
        Vector3 above = player.t.position + new Vector3(0, 0.8f, 0);   // 안내 글자는 플레이어 머리 위
        if (Inv(it.type) >= ItemMax) { ShowPopup(above, "아이템 칸이 가득!", Color.white); return; }
        AddItem(it.type, 1);
        ShowPopup(above, ItemNames[it.type] + " 획득! [" + (it.type + 1) + "]", Color.white);
    }

    void RemoveItem(int i)
    {
        if (items[i].t != null) Destroy(items[i].t.gameObject);
        items.RemoveAt(i);
    }

    void ClearItems()
    {
        for (int i = items.Count - 1; i >= 0; i--) RemoveItem(i);
        foreach (var p in popups) if (p.t != null) Destroy(p.t.gameObject);
        popups.Clear();
    }

    // ================= 떠오르는 글자 (v2.5) =================
    void ShowPopup(Vector3 pos, string text, Color color)
    {
        if (font == null) return;
        var go = new GameObject("Popup");
        go.transform.position = new Vector3(pos.x, pos.y, 0f);
        var tm = go.AddComponent<TextMesh>();
        tm.font = font;
        tm.text = text;
        tm.fontSize = 56;
        tm.characterSize = 0.06f;
        tm.anchor = TextAnchor.MiddleCenter;
        tm.alignment = TextAlignment.Center;
        tm.fontStyle = FontStyle.Bold;
        tm.color = color;
        var mr = go.GetComponent<MeshRenderer>();
        mr.sharedMaterial = font.material;
        mr.sortingOrder = 20;
        popups.Add(new Popup { t = go.transform, tm = tm, life = 0.9f, color = color });
    }

    void UpdatePopups()
    {
        float dt = Time.deltaTime;
        for (int i = popups.Count - 1; i >= 0; i--)
        {
            var p = popups[i];
            p.life -= dt;
            p.t.position += Vector3.up * 1.2f * dt;
            var c = p.color;
            c.a = Mathf.Clamp01(p.life / 0.4f);
            p.tm.color = c;
            if (p.life <= 0f) { Destroy(p.t.gameObject); popups.RemoveAt(i); }
        }
    }



    // 카메라는 플레이어를 좌우로만 따라가고, 맵 끝에서는 멈춘다
    void LateUpdate()
    {
        // 가로 화면(PC)에서는 높이 기준으로 UI 크기를 맞춰 결과 카드가 잘리지 않게 한다
        if (uiScaler != null) uiScaler.matchWidthOrHeight = Screen.width > Screen.height ? 1f : 0.5f;
        // 버전 글자는 결과 카드와 겹치지 않게, 결과 화면에서는 숨긴다
        if (verText != null && resultPanel != null) verText.enabled = !resultPanel.activeSelf && !startPanel.activeSelf;   // 시작 화면에서는 손님 줄에 버전 표시
        // 결과 화면에 있는 동안 광고가 준비되거나 없어지면 2배 버튼도 따라서 켜고 끈다 (실습 8)
        if (doubleButton != null && resultPanel != null && resultPanel.activeSelf && DummyAds.Instance != null)
        {
            bool adReady = !doubled && DummyAds.Instance.IsRewardedReady();
            doubleButton.SetActive(adReady);
            coinDoubleButton.SetActive(adReady && DummyIAP.IsReady);   // 코인은 결제 모듈이 준비됐을 때만
        }

        // 시작·로그인 화면에서는 스틱, 배송 버튼, 아이템 칸을 숨김 (상점 버튼과 겹치지 않게)
        if (startPanel != null && loginPanel != null && stick != null)
        {
            bool showCtrl = !startPanel.activeSelf && !loginPanel.activeSelf;
            if (stick.gameObject.activeSelf != showCtrl)
            {
                stick.gameObject.SetActive(showCtrl);
                deliverImg.gameObject.SetActive(showCtrl);
                for (int i = 0; i < 3; i++) if (slotImg[i] != null) slotImg[i].gameObject.SetActive(showCtrl);
            }
        }

        if (cam == null || player == null) return;
        viewHalf = cam.orthographicSize * cam.aspect;
        float maxX = Mathf.Max(0f, MapHalfW - viewHalf);
        float cx = Mathf.Clamp(player.t.position.x, -maxX, maxX);
        Vector3 shake = Vector3.zero;
        if (shakeTimer > 0) { shakeTimer -= Time.deltaTime; shake = (Vector3)(Random.insideUnitCircle * 0.12f); }
        cam.transform.position = new Vector3(cx, 0f, -10f) + shake;
        UpdateArrow(cx);
        UpdatePopups();
    }

    // 목적지가 화면 밖이면 화면 가장자리에 방향 화살표를 띄운다 (배송지마다 하나)
    void UpdateArrow(float cx)
    {
        float edgeX = viewHalf - 0.6f;
        for (int k = 0; k < MaxOrders; k++)
        {
            var arrow = arrows[k];
            if (arrow == null) continue;
            if (!playing || k >= orders.Count) { arrow.enabled = false; HideArrowLabel(k); continue; }
            var o = orders[k];
            Vector2 hp = houses[o.house].t.position;
            float dx = hp.x - cx;
            if (Mathf.Abs(dx) <= edgeX) { arrow.enabled = false; HideArrowLabel(k); continue; }

            arrow.enabled = true;
            float side = Mathf.Sign(dx);
            float bob = Mathf.PingPong(Time.time * 2f, 0.25f);
            float inset = k * 0.9f; // 두 화살표가 겹치지 않게 두 번째는 조금 안쪽
            arrow.transform.position = new Vector3(cx + side * (edgeX - inset - bob), hp.y, 0f);
            arrow.transform.rotation = Quaternion.Euler(0, 0, side > 0 ? 0f : 180f);
            bool hurry = Mathf.Clamp01(o.timer / o.limit) < 0.35f;
            arrow.color = hurry ? Red : Yellow;
            // 시간이 모자라면 화살표 위에 남은 초 표시
            var lab = arrowLabels[k];
            if (lab != null)
            {
                var lmr = lab.GetComponent<MeshRenderer>();
                lmr.enabled = hurry;
                if (hurry)
                {
                    lab.text = Mathf.CeilToInt(o.timer).ToString();
                    lab.transform.position = arrow.transform.position + new Vector3(0, 0.75f, 0);
                }
            }
        }
    }

    void HideArrowLabel(int k)
    {
        if (arrowLabels[k] != null) arrowLabels[k].GetComponent<MeshRenderer>().enabled = false;
    }

    bool Overlap(Box a, Box b)
    {
        Vector2 d = a.t.position - b.t.position;
        return Mathf.Abs(d.x) < (a.size.x + b.size.x) * 0.5f * HitScale && Mathf.Abs(d.y) < (a.size.y + b.size.y) * 0.5f * HitScale;
    }

    void UpdateVisuals()
    {
        int ready = DeliverableOrder();
        float pulse = Mathf.PingPong(Time.time * 3f, 1f);
        if (HasHouseArt)
        {
            // 그림이 있을 때: 집 색은 그대로, 배송지 집 뒤의 노란 테두리가 깜빡임 (배송 가능하면 주황)
            foreach (var g in houseGlows) g.enabled = false;
            for (int k = 0; k < orders.Count; k++)
            {
                var g = houseGlows[orders[k].house];
                g.enabled = true;
                Color baseCol = orders[k].urgent ? Red : Yellow;    // 급배송 집은 빨갛게 깜빡임
                g.color = (k == ready) ? Orange : new Color(baseCol.r, baseCol.g, baseCol.b, Mathf.Lerp(0.35f, 1f, pulse));
            }
        }
        else
        {
            Color blink = Color.Lerp(HouseCol, Yellow, pulse);
            foreach (var h in houses) h.sr.color = HouseCol;
            for (int k = 0; k < orders.Count; k++)
                houses[orders[k].house].sr.color = (k == ready) ? Orange : blink;
        }

        for (int k = 0; k < MaxOrders; k++)
        {
            bool on = k < orders.Count;
            barBgs[k].enabled = on; barFills[k].enabled = on; markers[k].enabled = on;
            if (!on) continue;
            Vector2 hp = houses[orders[k].house].t.position;
            float ratio = Mathf.Clamp01(orders[k].timer / orders[k].limit);
            barBgs[k].transform.position = hp + new Vector2(0, 0.7f);
            barFills[k].transform.localScale = new Vector3(1.3f * ratio, 0.18f, 1);
            barFills[k].transform.position = hp + new Vector2(-0.65f + 0.65f * ratio, 0.7f);
            barFills[k].color = ratio < 0.35f ? Red : Yellow;
            markers[k].transform.position = hp + new Vector2(0, 1.0f + Mathf.PingPong(Time.time, 0.2f));
            markers[k].color = orders[k].urgent ? Red : Yellow;
        }

        scoreText.text = "점수 " + score;
        timeText.text = Mathf.CeilToInt(timeLeft).ToString();
        timeText.color = timeLeft <= 10f ? Red : Color.white;
        float beat = timeLeft <= 10f ? 1f + 0.15f * Mathf.Max(0f, 1f - Mathf.Repeat(timeLeft, 1f) * 4f) : 1f;   // 마지막 10초는 1초마다 숫자가 툭
        timeText.transform.localScale = new Vector3(beat, beat, 1f);
        float mult = ComboMultiplier();
        infoText.text = "배송 " + success + "\n콤보 " + combo + (mult > 1f ? "  x" + mult.ToString("0.#") : "");
        if (stunTimer > 0) hintText.text = "쿵! 택배를 하나 잃었다. 잠깐 배송 불가";
        else if (HasUrgent() && ready < 0) hintText.text = "빨간 집은 급배송! 빨리 가면 점수 2배";
        else if (ready >= 0) hintText.text = "배송 버튼을 누르세요!";
        else if (orders.Count > 1) hintText.text = "배송지 2곳! 급한 곳부터 가세요";
        else hintText.text = "깜빡이는 배송지로 이동하세요";
        deliverImg.color = ready >= 0 ? Yellow : new Color(0.6f, 0.6f, 0.6f, 0.8f);
        // 아이템 칸: 개수, 효과 남은 시간(어두운 부채꼴 + 칸 위 숫자)
        for (int i = 0; i < 3; i++)
        {
            int n = Inv(i);
            slotCount[i].text = "x" + n;
            float left = i == 1 ? invincibleTimer : (i == 2 ? speedTimer : 0f);
            float total = i == 1 ? HelmetTime : ShoeTime;
            bool active = left > 0f;
            slotIcon[i].color = n > 0 || active ? Color.white : new Color(1, 1, 1, 0.3f);
            slotCool[i].fillAmount = active ? left / total : 0f;
            slotTimer[i].text = active ? left.ToString("0.0") + "초" : "";
            slotImg[i].color = active ? new Color(1f, 0.82f, 0.25f, 0.6f) : new Color(0, 0, 0, 0.45f);
        }
        // 시계 효과: 타이머 옆 '+5초'가 떠오르며 사라짐
        if (bonusTimer > 0f)
        {
            bonusTimer -= Time.deltaTime;
            bonusText.text = "+" + ClockBonus.ToString("0") + "초";
            bonusText.color = new Color(1f, 0.82f, 0.25f, Mathf.Clamp01(bonusTimer / 0.5f));
            bonusText.rectTransform.anchoredPosition = new Vector2(0, (1.2f - bonusTimer) * 14f);
        }
        else bonusText.text = "";
        // 아이템 칸을 꾹 누르고 있으면 설명
        if (pressSlot >= 0 && !tipShown && Time.unscaledTime - pressTime > 0.4f)
        {
            tipShown = true;
            tipText.text = "<b>" + ItemNames[pressSlot] + "</b>  [" + (pressSlot + 1) + "번 키]\n" + ItemDesc[pressSlot];
            tipPanel.SetActive(true);
        }
    }

    // ================= 결과 화면 =================
    void EndGame()
    {
        playing = false;
        DummyAnalytics.Log("game_over", "score", score, "delivered", success);   // 14강: 판마다 한 번 (playing일 때만 불림)
        ClearItems();
        invincibleTimer = 0f;
        int best = PlayerPrefs.GetInt(BestKey, 0);
        bool newBest = score > best;
        if (newBest) { best = score; PlayerPrefs.SetInt(BestKey, best); PlayerPrefs.Save(); }

        // 별은 배송 건수 기준
        int stars = 0;
        foreach (int need in StarDeliveries) if (success >= need) stars++;
        starText.text = new string('★', stars) + new string('☆', 3 - stars);
        string nextStar = stars < StarDeliveries.Length
            ? "다음 별까지 " + (StarDeliveries[stars] - success) + "건"
            : "별 3개 달성!";
        resultText.text =
            "점수  " + score + (newBest ? "  (신기록!)" : "") + "\n" +
            "배송 성공  " + success + "건 · 실패  " + fail + "건\n" +
            "급배송  " + urgentDone + "건 · 아이템  " + itemsGot + "개\n" +
            "최고 콤보  " + maxCombo + "\n" +
            "최고 기록  " + best + "\n" +
            nextStar;
        resultPanel.SetActive(true);
        bool adReady = !doubled && DummyAds.Instance.IsRewardedReady();   // 광고가 준비됐을 때만 (실습 8)
        doubleButton.SetActive(adReady);
        coinDoubleButton.SetActive(adReady && DummyIAP.IsReady);
        Play(sEnd);

        StopAllCoroutines();
        StartCoroutine(SubmitAndShowRanking(playerName, score, score > 0 && Uid != ""));
    }

    // ================= 랭킹 =================
    bool RankingReady() { return !FirebaseUrl.Contains("YOUR-PROJECT"); }

    // 점수를 저장하고, 결과 화면이 열려 있는 동안 RankRefresh초마다 랭킹을 새로 불러온다
    IEnumerator SubmitAndShowRanking(string name, int myScore, bool submit)
    {
        if (!RankingReady()) { rankText.text = "랭킹 서버 설정 전이에요"; yield break; }
        rankText.text = "랭킹 불러오는 중...";

        if (submit)
        {
            // idToken은 1시간 유효. 50분이 넘었으면 같은 손님의 새 토큰부터 받는다 (강의노트 2.14)
            if (Time.realtimeSinceStartup - tokenTime > 3000f) yield return SignIn(false);

            // 내 칸 = scores/{uid}. 먼저 서버의 내 기록을 읽고, 더 높을 때만 덮어쓴다 (실습 7)
            string myUrl = FirebaseUrl + "/scores/" + Uid + ".json?auth=" + IdToken;
            int serverBest = 0;
            using (var get = UnityWebRequest.Get(myUrl))
            {
                yield return get.SendWebRequest();
                string old = get.downloadHandler.text;
                if (get.result == UnityWebRequest.Result.Success && old.StartsWith("{"))
                    serverBest = JsonUtility.FromJson<ScoreData>(old).score;
            }
            if (myScore > serverBest)
            {
                // time은 Firebase 서버 시간으로 기록된다
                string body = "{\"name\":\"" + name + "\",\"score\":" + myScore + ",\"time\":{\".sv\":\"timestamp\"}}";
                using (var req = UnityWebRequest.Put(myUrl, Encoding.UTF8.GetBytes(body)))
                {
                    req.SetRequestHeader("Content-Type", "application/json");
                    yield return req.SendWebRequest();
                    if (req.result == UnityWebRequest.Result.Success) Debug.Log("saved " + myScore);
                    else Debug.LogWarning("save failed " + req.error + " " + req.downloadHandler.text);
                }
            }
        }

        // 같은 이름이 여러 줄 차지하지 않도록 넉넉히 받아 와서 이름별 최고 기록만 남긴다
        string url = FirebaseUrl + "/scores.json?orderBy=%22score%22&limitToLast=" + (RankShow * 10);
        while (resultPanel.activeSelf && !playing)
        {
            using (var req = UnityWebRequest.Get(url))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                    ShowRanking(ParseScores(req.downloadHandler.text), name, submit ? myScore : -1);
                else
                {
                    rankText.text = "랭킹을 불러오지 못했어요\n(인터넷 연결 확인)";
                    Debug.LogWarning("랭킹 불러오기 실패: " + req.error + " " + req.downloadHandler.text);
                }
            }
            yield return new WaitForSeconds(RankRefresh);
        }
    }

    // Firebase 응답 {"키":{"name":"..","score":123,"time":..}, ...} 에서 이름과 점수만 꺼내 높은 순으로 정렬
    List<KeyValuePair<string, int>> ParseScores(string json)
    {
        var list = new List<KeyValuePair<string, int>>();
        if (string.IsNullOrEmpty(json) || json == "null") return list;
        foreach (Match m in Regex.Matches(json, @"\{[^{}]*\}"))
        {
            var nm = Regex.Match(m.Value, @"""name""\s*:\s*""((?:\\.|[^""\\])*)""");
            var sc = Regex.Match(m.Value, @"""score""\s*:\s*(\d+)");
            if (!nm.Success || !sc.Success) continue;
            string n;
            try { n = Regex.Unescape(nm.Groups[1].Value); } catch { n = nm.Groups[1].Value; }
            list.Add(new KeyValuePair<string, int>(n, int.Parse(sc.Groups[1].Value)));
        }
        list.Sort((a, b) => b.Value.CompareTo(a.Value));
        // 이름별 최고 기록만 남기고 상위 RankShow개
        var seen = new HashSet<string>();
        var best = new List<KeyValuePair<string, int>>();
        foreach (var e in list)
        {
            if (!seen.Add(e.Key)) continue;
            best.Add(e);
            if (best.Count >= RankShow) break;
        }
        return best;
    }

    void ShowRanking(List<KeyValuePair<string, int>> list, string me, int myScore)
    {
        var sb = new StringBuilder("실시간 랭킹 TOP " + RankShow + "\n");
        if (list.Count == 0) sb.Append("아직 기록이 없어요");
        bool marked = false;
        for (int i = 0; i < list.Count; i++)
        {
            bool mine = !marked && list[i].Key == me && list[i].Value == myScore;
            if (mine) marked = true;
            sb.Append(i + 1).Append("위  ").Append(list[i].Key).Append("  ").Append(list[i].Value);
            if (mine) sb.Append("  (나)");
            sb.Append('\n');
        }
        rankText.text = sb.ToString().TrimEnd();
    }

    // ================= UI =================
    void BuildUI()
    {
        if (EventSystem.current == null)
        {
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
#if ENABLE_INPUT_SYSTEM
            es.AddComponent<InputSystemUIInputModule>();
#else
            es.AddComponent<StandaloneInputModule>();
#endif
        }

        var cgo = new GameObject("Canvas");
        var canvas = cgo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10;
        var scaler = cgo.AddComponent<CanvasScaler>();
        uiScaler = scaler;
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(480, 854);
        scaler.matchWidthOrHeight = 0.5f;
        cgo.AddComponent<GraphicRaycaster>();
        var root = cgo.transform;

        // 상단 정보 영역
        // 버전 표시: 스틱과 배송 버튼 사이 가운데 높이 (폰 브라우저 아래 막대에 가려지지 않게) (시작, 플레이, 결과 화면 모두에서 보임)
        verText = MakeText(root, GameVersion, 22, TextAnchor.MiddleCenter, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 110));
        verText.color = new Color(1, 1, 1, 0.85f);

        var top = MakeImage("TopBar", root, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(0, 80), new Color(0, 0, 0, 0.45f));
        top.raycastTarget = false;
        scoreText = MakeText(top.transform, "점수 0", 24, TextAnchor.MiddleLeft, new Vector2(0, 0), new Vector2(0.4f, 1), new Vector2(16, 0));
        timeText = MakeText(top.transform, "60", 40, TextAnchor.MiddleCenter, new Vector2(0.35f, 0), new Vector2(0.65f, 1), Vector2.zero);
        infoText = MakeText(top.transform, "", 20, TextAnchor.MiddleRight, new Vector2(0.6f, 0), new Vector2(1, 1), new Vector2(-16, 0));
        bonusText = MakeText(top.transform, "", 26, TextAnchor.MiddleLeft, new Vector2(0.58f, 0), new Vector2(0.75f, 1), Vector2.zero);   // 시계: 타이머 오른쪽
        bonusText.raycastTarget = false;
        hintText = MakeText(root, "", 22, TextAnchor.MiddleCenter, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -100));
        hintText.rectTransform.sizeDelta = new Vector2(0, 40);

        // 하단 조작 영역: 왼쪽 가상 스틱
        // 둥근 바닥 + 화살표 4개로 '밀어서 움직이는 스틱'임을 보여 줌 (모바일 피드백)
        var stickBase = MakeImage("Stick", root, Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), new Vector2(110, 110), new Vector2(170, 170), Color.white);
        stickBase.sprite = stickSprite;
        var knob = MakeImage("Knob", stickBase.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(72, 72), Color.white);
        knob.sprite = knobSprite;
        knob.raycastTarget = false;
        stick = stickBase.gameObject.AddComponent<VirtualStick>();
        stick.knob = knob.rectTransform;

        // 하단 조작 영역: 오른쪽 배송 버튼
        deliverImg = MakeImage("DeliverButton", root, new Vector2(1, 0), new Vector2(1, 0), new Vector2(0.5f, 0.5f), new Vector2(-100, 110), new Vector2(150, 150), Yellow);
        var btn = deliverImg.gameObject.AddComponent<Button>();
        btn.onClick.AddListener(TryDeliver);
        MakeText(deliverImg.transform, "배송", 34, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;
        // 보관한 아이템 버튼 (배송 버튼 위, v2.5)
        Sprite[] icons = { clockIcon, helmetIcon, shoeIcon };
        for (int i = 0; i < 3; i++)
        {
            var bg = MakeItemSlot("Slot" + (i + 1), root, new Vector2(-235 + i * 90, 250), icons[i], i);
            var kt = MakeText(bg.transform, (i + 1).ToString(), 20, TextAnchor.UpperLeft, Vector2.zero, Vector2.one, Vector2.zero);   // 단축키 번호
            kt.rectTransform.offsetMin = new Vector2(6, 0); kt.rectTransform.offsetMax = new Vector2(0, -2); kt.raycastTarget = false; kt.color = Yellow;
        }
        // 꾹 눌렀을 때 뜨는 설명 (아이템 칸 위)
        var tip = MakeImage("ItemTip", root, new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0), new Vector2(-12, 330), new Vector2(330, 84), new Color(0, 0, 0, 0.8f));
        tip.raycastTarget = false;
        tipText = MakeText(tip.transform, "", 20, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        tipText.raycastTarget = false;
        tipPanel = tip.gameObject;
        tipPanel.SetActive(false);

        // 결과 화면
        var dim = MakeImage("ResultPanel", root, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0, 0, 0, 0.75f));
        resultPanel = dim.gameObject;
        var card = MakeImage("Card", dim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(380, 700), Hex("#FFF8EC"));
        var title = MakeText(card.transform, "배송 종료!", 40, TextAnchor.MiddleCenter, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -50));
        title.color = Hex("#3A2E22");
        starText = MakeText(card.transform, "", 48, TextAnchor.MiddleCenter, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -115));
        starText.color = Hex("#F5B700");
        resultText = MakeText(card.transform, "", 22, TextAnchor.UpperCenter, new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, -160));
        resultText.color = Hex("#3A2E22");
        resultText.rectTransform.offsetMin = new Vector2(20, 340);
        resultText.rectTransform.offsetMax = new Vector2(-20, -160);
        // 결과 아래 실시간 랭킹
        rankText = MakeText(card.transform, "", 20, TextAnchor.UpperCenter, new Vector2(0, 1), new Vector2(1, 1), Vector2.zero);
        rankText.color = Hex("#3A2E22");
        rankText.supportRichText = false;
        rankText.rectTransform.pivot = new Vector2(0.5f, 1f);
        rankText.rectTransform.anchoredPosition = new Vector2(0, -370);
        rankText.rectTransform.sizeDelta = new Vector2(0, 170);
        var again = MakeImage("RestartButton", card.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-70, 30), new Vector2(200, 64), Blue);
        again.gameObject.AddComponent<Button>().onClick.AddListener(RestartWithAd);
        MakeText(again.transform, "다시 하기", 28, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        // 메인으로 (상점에서 아이템을 사고 싶을 때)
        var home = MakeImage("MainButton", card.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(110, 30), new Vector2(130, 64), Hex("#7A7F87"));
        home.gameObject.AddComponent<Button>().onClick.AddListener(GoMain);
        MakeText(home.transform, "메인·상점", 22, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        // 보상형 광고 버튼 (11강 실습 5). 다시 하기 버튼 바로 위, 받는 것을 글자에 적음
        var dbl = MakeImage("DoubleButton", card.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-88, 104), new Vector2(168, 52), Orange);
        dbl.gameObject.AddComponent<Button>().onClick.AddListener(WatchAdForItem);
        MakeText(dbl.transform, "▶ 광고: 아이템 1개", 19, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;
        // 코인으로 점수 2배 (13강 실습 9). 광고 버튼 옆
        var cdb = MakeImage("AdCoinButton", card.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(88, 104), new Vector2(168, 52), Orange);
        cdb.gameObject.AddComponent<Button>().onClick.AddListener(WatchAdForCoins);
        MakeText(cdb.transform, "▶ 광고: 코인 " + AdCoins + "개", 19, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;
        coinDoubleButton = cdb.gameObject;
        coinDoubleButton.SetActive(false);
        doubleButton = dbl.gameObject;
        doubleButton.SetActive(false);
        resultPanel.SetActive(false);

        // 시작 화면
        var sdim = MakeImage("StartPanel", root, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0, 0, 0, 0.75f));
        startPanel = sdim.gameObject;
        var st = MakeText(sdim.transform, "택배기사", 56, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 230));
        st.color = Yellow;
        MakeText(sdim.transform, "60초 배송", 40, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 165));
        MakeText(sdim.transform, "1. 깜빡이는 집 앞 도로에서 배송 (최대 2곳)\n2. 잔디는 못 밟아요, 골목길로 건너기\n3. 아이템은 1·2·3번 키 (꾹 누르면 설명)\n4. 빨간 집은 급배송, 점수 2배", 20, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 48));
        startBestText = MakeText(sdim.transform, "", 26, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, -30));
        nameInput = MakeInput(sdim.transform, new Vector2(0, -100), new Vector2(260, 56), "이름 입력 (최대 " + NameMax + "자)");
        var startBtn = MakeImage("StartButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -190), new Vector2(240, 80), Yellow);
        startBtn.gameObject.AddComponent<Button>().onClick.AddListener(StartGame);
        MakeText(startBtn.transform, "START", 34, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;
        // 로그인한 손님 번호와 로그아웃 버튼 (강의노트 실습 5의 Menu 씬 역할)
        userText = MakeText(sdim.transform, "", 22, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 300));
        userText.color = new Color(1, 1, 1, 0.9f);
        var outBtn = MakeImage("LogoutButton", sdim.transform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-12, -12), new Vector2(120, 44), new Color(1, 1, 1, 0.25f));
        outBtn.gameObject.AddComponent<Button>().onClick.AddListener(Logout);
        MakeText(outBtn.transform, "로그아웃", 20, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);

        // 상점 (13강 실습 3). START 아래: 가진 코인, 상품 버튼 두 개, 구매 결과 안내
        coinText = MakeText(sdim.transform, "", 22, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, -258));
        coinText.color = Yellow;
        var cBtn = MakeImage("CoinBuyButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-200, -318), new Vector2(96, 64), new Color(1, 1, 1, 0.9f));
        coinBuyButton = cBtn.gameObject.AddComponent<Button>();
        coinBuyButton.onClick.AddListener(BuyCoins);
        coinBuyText = MakeText(cBtn.transform, "", 14, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        coinBuyText.color = Color.black;
        var aBtn = MakeImage("NoAdsBuyButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-100, -318), new Vector2(96, 64), new Color(1, 1, 1, 0.9f));
        noAdsBuyButton = aBtn.gameObject.AddComponent<Button>();
        noAdsBuyButton.onClick.AddListener(BuyNoAds);
        noAdsBuyText = MakeText(aBtn.transform, "", 14, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        noAdsBuyText.color = Color.black;
        // 코인으로 사는 아이템 (v2.5)
        var kBtn = MakeImage("ClockBuyButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -318), new Vector2(96, 64), Yellow);
        clockBuyButton = kBtn.gameObject.AddComponent<Button>();
        clockBuyButton.onClick.AddListener(BuyClock);
        clockBuyText = MakeText(kBtn.transform, "시계\n코인 " + ItemPrice, 15, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        clockBuyText.color = Color.black;
        clockBuyText.rectTransform.offsetMin = new Vector2(30, 0);
        var kIcon = MakeImage("Icon", kBtn.transform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(3, 0), new Vector2(32, 32), Color.white);
        kIcon.sprite = clockIcon; kIcon.raycastTarget = false;
        var hBtn = MakeImage("HelmetBuyButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(100, -318), new Vector2(96, 64), Yellow);
        helmetBuyButton = hBtn.gameObject.AddComponent<Button>();
        helmetBuyButton.onClick.AddListener(BuyHelmet);
        helmetBuyText = MakeText(hBtn.transform, "헬멧\n코인 " + ItemPrice, 15, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        helmetBuyText.color = Color.black;
        helmetBuyText.rectTransform.offsetMin = new Vector2(30, 0);
        var hIcon = MakeImage("Icon", hBtn.transform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(3, 0), new Vector2(32, 32), Color.white);
        hIcon.sprite = helmetIcon; hIcon.raycastTarget = false;
        var sBtn = MakeImage("ShoeBuyButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(200, -318), new Vector2(96, 64), Yellow);
        shoeBuyButton = sBtn.gameObject.AddComponent<Button>();
        shoeBuyButton.onClick.AddListener(BuyShoe);
        shoeBuyText = MakeText(sBtn.transform, "신발\n코인 " + ItemPrice, 15, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        shoeBuyText.color = Color.black;
        shoeBuyText.rectTransform.offsetMin = new Vector2(30, 0);
        var sIcon = MakeImage("Icon", sBtn.transform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(3, 0), new Vector2(32, 32), Color.white);
        sIcon.sprite = shoeIcon; sIcon.raycastTarget = false;
        shopStatus = MakeText(sdim.transform, "", 19, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, -372));
        shopStatus.color = new Color(1, 1, 1, 0.85f);
        SetShopButtons(false);

        // 로그인 화면 (강의노트 실습 5의 Login 씬 역할). 가장 위에 그려지도록 마지막에 만든다
        var ldim = MakeImage("LoginPanel", root, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0, 0, 0, 0.85f));
        loginPanel = ldim.gameObject;
        var lt = MakeText(ldim.transform, "택배기사", 56, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 200));
        lt.color = Yellow;
        MakeText(ldim.transform, "60초 배송", 40, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 135));
        var guestBtn = MakeImage("GuestLoginButton", ldim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -20), new Vector2(260, 80), Yellow);
        guestBtn.gameObject.AddComponent<Button>().onClick.AddListener(GuestLogin);
        MakeText(guestBtn.transform, "게스트 로그인", 32, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;
        loginStatus = MakeText(ldim.transform, "", 22, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, -110));
    }

    // 플레이 중 아이템 칸: 어두운 칸 + 그림 + 개수 + 효과 남은 시간(부채꼴, 칸 위 숫자)
    // 짧게 누르면 사용, 꾹 누르면 설명 (Button 대신 EventTrigger로 누름/뗌을 따로 받음)
    Image MakeItemSlot(string name, Transform parent, Vector2 pos, Sprite icon, int index)
    {
        var bg = MakeImage(name, parent, new Vector2(1, 0), new Vector2(1, 0), new Vector2(0.5f, 0.5f), pos, new Vector2(84, 84), new Color(0, 0, 0, 0.45f));
        var et = bg.gameObject.AddComponent<EventTrigger>();
        var down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
        down.callback.AddListener(_ => SlotDown(index));
        et.triggers.Add(down);
        var up = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
        up.callback.AddListener(_ => SlotUp(index));
        et.triggers.Add(up);
        var iconImg = MakeImage("Icon", bg.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 6), new Vector2(62, 62), Color.white);
        iconImg.sprite = icon;
        iconImg.raycastTarget = false;
        var cool = MakeImage("Cool", bg.transform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0, 0, 0, 0.55f));
        cool.sprite = whiteSprite;
        cool.type = Image.Type.Filled;
        cool.fillMethod = Image.FillMethod.Radial360;
        cool.fillOrigin = (int)Image.Origin360.Top;
        cool.fillClockwise = false;
        cool.fillAmount = 0f;
        cool.raycastTarget = false;
        var count = MakeText(bg.transform, "", 20, TextAnchor.LowerRight, Vector2.zero, Vector2.one, Vector2.zero);
        count.rectTransform.offsetMin = new Vector2(0, 2); count.rectTransform.offsetMax = new Vector2(-6, 0);
        count.raycastTarget = false;
        // 칸 바로 위: 효과 남은 초
        var timer = MakeText(bg.transform, "", 24, TextAnchor.LowerCenter, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 4));
        timer.rectTransform.pivot = new Vector2(0.5f, 0f);
        timer.rectTransform.sizeDelta = new Vector2(20, 34);
        timer.color = Yellow;
        timer.raycastTarget = false;
        slotImg[index] = bg; slotIcon[index] = iconImg; slotCool[index] = cool; slotCount[index] = count; slotTimer[index] = timer;
        return bg;
    }

    Image MakeImage(string name, Transform parent, Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size, Color c)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = aMin; rt.anchorMax = aMax; rt.pivot = pivot;
        rt.anchoredPosition = pos; rt.sizeDelta = size;
        var img = go.AddComponent<Image>();
        img.color = c;
        return img;
    }

    InputField MakeInput(Transform parent, Vector2 pos, Vector2 size, string placeholder)
    {
        var bg = MakeImage("NameInput", parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, size, Color.white);
        var txt = MakeText(bg.transform, "", 26, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        txt.color = Color.black;
        txt.supportRichText = false;
        var ph = MakeText(bg.transform, placeholder, 22, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        ph.color = new Color(0, 0, 0, 0.4f);
        var input = bg.gameObject.AddComponent<InputField>();
        input.targetGraphic = bg;
        input.textComponent = txt;
        input.placeholder = ph;
        input.characterLimit = NameMax;
        input.lineType = InputField.LineType.SingleLine;

#if UNITY_WEBGL && !UNITY_EDITOR
        // PC 브라우저: Unity 입력 칸은 한글이 안 쳐지므로, 누르면 브라우저 입력창을 띄운다
        // (폰은 Unity가 자체 입력창을 띄워 주므로 그대로 둔다)
        if (!Application.isMobilePlatform)
        {
            input.interactable = false;
            input.transition = Selectable.Transition.None;
            bg.color = Color.white;  // 비활성처럼 회색으로 보이지 않게
            txt.color = Color.black;
            var trigger = bg.gameObject.AddComponent<EventTrigger>();
            var entry = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
            entry.callback.AddListener(_ => OpenNamePrompt(nameInput != null ? nameInput.text : "", NameMax));
            trigger.triggers.Add(entry);
        }
#endif
        return input;
    }

    Text MakeText(Transform parent, string s, int size, TextAnchor align, Vector2 aMin, Vector2 aMax, Vector2 pos)
    {
        var go = new GameObject("Text", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = aMin; rt.anchorMax = aMax;
        rt.anchoredPosition = pos;
        rt.sizeDelta = (aMin == aMax) ? new Vector2(300, 60) : (aMin.y == aMax.y ? new Vector2(0, 60) : Vector2.zero);
        var tx = go.AddComponent<Text>();
        tx.font = font;
        tx.fontSize = size;
        tx.alignment = align;
        tx.color = Color.white;
        tx.text = s;
        tx.raycastTarget = false;
        tx.horizontalOverflow = HorizontalWrapMode.Overflow;
        tx.verticalOverflow = VerticalWrapMode.Overflow;
        return tx;
    }

    // 한글 입력(IME)이 켜져 있으면 W/A/S/D가 글자 조합으로 처리되어 게임이 키를 못 받는다.
    // 이름을 입력할 때만 켜고, 플레이 중에는 끈다.
    void SetIme(bool on)
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null) Keyboard.current.SetIMEEnabled(on);
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        Input.imeCompositionMode = on ? IMECompositionMode.Auto : IMECompositionMode.Off;
#endif
        if (!on && EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null); // 이름 칸 선택 해제
    }

    // ================= 입력 (Input System / 기존 Input 둘 다 지원) =================
    Vector2 ReadMove()
    {
        Vector2 v = stick != null ? stick.Value : Vector2.zero;
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        if (k != null)
        {
            if (k.aKey.isPressed || k.leftArrowKey.isPressed) v.x -= 1;
            if (k.dKey.isPressed || k.rightArrowKey.isPressed) v.x += 1;
            if (k.sKey.isPressed || k.downArrowKey.isPressed) v.y -= 1;
            if (k.wKey.isPressed || k.upArrowKey.isPressed) v.y += 1;
        }
#else
        v.x += Input.GetAxisRaw("Horizontal");
        v.y += Input.GetAxisRaw("Vertical");
#endif
        return Vector2.ClampMagnitude(v, 1f);
    }

    bool DeliverKey()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Space);
#endif
    }

    // 숫자 키 1, 2 (키보드 위쪽 숫자와 오른쪽 숫자패드 둘 다)
    bool ItemKey(int n)
    {
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        if (k == null) return false;
        if (n == 1) return k.digit1Key.wasPressedThisFrame || k.numpad1Key.wasPressedThisFrame;
        if (n == 2) return k.digit2Key.wasPressedThisFrame || k.numpad2Key.wasPressedThisFrame;
        return k.digit3Key.wasPressedThisFrame || k.numpad3Key.wasPressedThisFrame;
#else
        if (n == 1) return Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1);
        if (n == 2) return Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2);
        return Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3);
#endif
    }

    bool RestartKey()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.R);
#endif
    }
}