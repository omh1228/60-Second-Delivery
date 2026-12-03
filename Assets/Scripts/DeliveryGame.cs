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
    const float StunTime = 1.5f;     // 충돌 시 기절 1.5초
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
    const string GameVersion = "v2.4";  // 화면 아래 가운데에 표시되는 버전 (빌드할 때마다 올리기)
    const int MaxOrders = 2;         // 동시에 뜨는 배송지 최대 개수
    const float MapHalfW = 12f;      // 맵 절반 너비. 화면 약 3장 폭 (넓히거나 좁히려면 이 값만 바꾸면 됨)

    class Box { public Transform t; public SpriteRenderer sr; public Vector2 size; }
    class Car : Box { public float speed; }
    class Order { public int house; public float timer, limit; } // 배송지 하나 (제한시간은 배송지마다 따로 흐름)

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
    readonly float[] lanes = { 3.3f, 2.2f, -0.2f, -1.3f };
    readonly float[] laneDir = { 1f, -1f, 1f, -1f };   // 차선마다 달리는 방향 (오른쪽 +1, 왼쪽 -1)
    readonly float[] houseRows = { 4.35f, 1.0f };      // 집 두 줄의 높이
    const float SidewalkY = -2.4f;                      // 인도(출발 위치) 높이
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
    GameObject doubleButton;          // 결과 화면의 '광고 보고 점수 2배' 버튼 (11강 실습 5)
    bool doubled;                     // 이번 판에 2배 보상을 받았는가 (한 판에 한 번)

    // ===== 결제 (13강) =====
    GameObject coinDoubleButton;      // 결과 화면의 '코인 30개로 점수 2배' 버튼 (실습 9)
    bool spending;                    // 코인을 깎는 중 (두 번 눌러 두 번 깎이지 않게)
    Text coinText, shopStatus, coinBuyText, noAdsBuyText;
    Button coinBuyButton, noAdsBuyButton;
    const int CoinDoubleCost = 30;    // 점수 2배에 드는 코인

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

    Color PlayerTint { get { return artCourier != null ? Color.white : Blue; } }

    void BuildWorld()
    {
        foreach (float y in lanes) MakeBox("Road", new Vector2(0, y), new Vector2(MapHalfW * 2 + 4, 1f), Road, 0);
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
        }
    }

    void SpawnCars(int type, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Vector2 size; Color c; float speed;
            if (type == 0) { size = new Vector2(1.0f, 0.6f); c = Hex("#FF8A3D"); speed = Random.Range(1.6f, 2.3f); }       // 일반 자동차
            else if (type == 1) { size = new Vector2(0.6f, 0.35f); c = Hex("#222831"); speed = Random.Range(3.2f, 4.0f); } // 오토바이
            else { size = new Vector2(1.8f, 0.8f); c = Hex("#9C6ADE"); speed = Random.Range(1.1f, 1.4f); }                 // 트럭
            int li = LaneFor(type, cars.Count); // cars.Count는 차를 만들 때마다 1씩 늘어나므로 차선이 번갈아 정해진다
            float y = lanes[li];
            float dir = laneDir[li];
            // 같은 차선의 다른 차와 겹치지 않는 자리를 찾는다 (최대 20번 시도)
            float x = Random.Range(-MapHalfW, MapHalfW);
            for (int tries = 0; tries < 20 && !LaneFree(y, x, size.x); tries++)
                x = Random.Range(-MapHalfW, MapHalfW);
            var b = MakeBox("Car", new Vector2(x, y), size, c, 3);
            ApplyArt(b, type == 0 ? artCar : type == 1 ? artMoto : artTruck);
            b.sr.flipX = dir < 0; // 그림은 오른쪽을 보고 있으므로, 왼쪽으로 가는 차는 뒤집는다
            cars.Add(new Car { t = b.t, sr = b.sr, size = size, speed = speed * dir });
        }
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
            if (Mathf.Abs(o.t.position.x - x) < (width + o.size.x) / 2 + CarGap * 2) return false;
        }
        return true;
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
        int n = 2 * CarDensity();
        if (s == 1) SpawnCars(0, n);
        else if (s == 2) SpawnCars(1, n);
        else SpawnCars(2, n);
    }

    float LimitFor(int s) { return s <= 1 ? 7f : (s == 2 ? 5f : 4f); }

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
    }

    // 코인, 상품 이름과 가격을 모듈에서 받아 표시 (가격을 코드에 적지 않음)
    void RefreshShop()
    {
        if (coinText == null) return;
        if (!DummyIAP.IsReady) { coinText.text = "코인 불러오는 중..."; return; }
        DummyProduct coin = DummyIAP.GetProduct("coin_100"), noAds = DummyIAP.GetProduct("no_ads");
        coinText.text = "코인 " + DummyIAP.Coins;
        if (coin != null) coinBuyText.text = coin.title + "\n" + coin.price;
        if (noAds != null) noAdsBuyText.text = DummyIAP.IsOwned("no_ads") ? "광고 제거\n구매 완료" : noAds.title + "\n" + noAds.price;
    }

    public void BuyCoins() { DummyIAP.Buy("coin_100", OnPurchase); }
    public void BuyNoAds() { DummyIAP.Buy("no_ads", OnPurchase); }

    // 결제가 끝나면 모듈이 부름. 결과 다섯 가지를 나눠서 안내 (실습 4, 6, 7)
    void OnPurchase(PurchaseResult result)
    {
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

    // 코인 30개로 점수 2배 (실습 9). 서버에서 코인을 깎은 뒤에만 보상
    public void SpendCoinsForDouble()
    {
        if (doubled || spending) return;
        spending = true;
        DummyIAP.Spend(CoinDoubleCost, OnSpent);
    }

    void OnSpent(bool ok)
    {
        spending = false;
        if (!ok || doubled) return;       // 코인이 모자라거나 저장 실패면 아무 일 없음
        doubled = true;
        doubleButton.SetActive(false);    // 광고 2배와 코인 2배는 한 판에 둘 중 하나만
        coinDoubleButton.SetActive(false);
        score *= 2;
        EndGame();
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
            DummyAds.Instance.ShowInterstitial(Restart);   // 괄호 없음: 광고가 닫히면 부를 함수를 넘김
        }
        else Restart();                                    // 광고가 없거나 조건이 안 맞으면 바로 다음 판
    }

    // 보상형 광고 (11강 실습 6): 버튼을 눌렀을 때만 시작
    public void WatchAdForDouble()
    {
        if (doubled) return;
        DummyAds.Instance.ShowRewarded(OnRewardClosed);
    }

    void OnRewardClosed(bool earned)
    {
        if (!earned || doubled) return;   // 중간에 닫았으면 보상 없음, 두 번 오면 한 번만
        doubled = true;
        doubleButton.SetActive(false);    // 한 판에 한 번만
        coinDoubleButton.SetActive(false);
        AdStats.Instance.Count("rewarded");
        score *= 2;
        EndGame();                        // 최고 점수 비교, 표시, 서버 저장을 다시
    }

    void Restart()
    {
        doubled = false;
        foreach (var c in cars) Destroy(c.t.gameObject);
        cars.Clear();
        score = success = fail = combo = maxCombo = 0;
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
        float limit = LimitFor(Mathf.Max(stage, 1));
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
        orders.Add(new Order { house = cand[Random.Range(0, cand.Count)], timer = limit, limit = limit });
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
        score += Mathf.RoundToInt(100 * ComboMultiplier());
        Play(combo == 5 || combo == 10 ? sComboUp : sDeliver);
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
        float edge = MapHalfW + 1.5f;
        foreach (var c in cars)
        {
            // 앞차에 가까우면 앞차보다 빨리 가지 않는다 (추월하거나 겹치지 않게)
            float speed = c.speed;
            float gap;
            var ahead = CarAhead(c, edge, out gap);
            if (ahead != null && gap < CarGap)
                speed = Mathf.Sign(c.speed) * Mathf.Min(Mathf.Abs(c.speed), Mathf.Abs(ahead.speed)) * Mathf.Clamp01(gap / CarGap);
            var p = c.t.position;
            p.x += speed * dt;
            if (p.x > edge) p.x = -edge;
            if (p.x < -edge) p.x = edge;
            c.t.position = p;
        }

        // 플레이어 이동과 충돌
        if (stunTimer > 0)
        {
            stunTimer -= dt;
            player.sr.color = Mathf.Repeat(Time.time * 10f, 1f) < 0.5f ? Red : PlayerTint;
        }
        else
        {
            player.sr.color = PlayerTint;
            Vector2 p = player.t.position;
            Vector2 mv = ReadMove();
            p += mv * PlayerSpeed * dt;
            p.x = Mathf.Clamp(p.x, -MapHalfW + 0.3f, MapHalfW - 0.3f);
            p.y = Mathf.Clamp(p.y, SidewalkY - 0.5f, houseRows[0] + 0.6f);
            player.t.position = p;

            // 움직이는 방향을 바라보게 회전 (그림은 위쪽이 앞)
            if (mv.sqrMagnitude > 0.01f)
            {
                float target = Mathf.Atan2(mv.y, mv.x) * Mathf.Rad2Deg - 90f;
                float cur = player.t.eulerAngles.z;
                player.t.rotation = Quaternion.Euler(0, 0, Mathf.MoveTowardsAngle(cur, target, 900f * dt));
            }

            foreach (var c in cars)
            {
                if (Overlap(player, c))
                {
                    stunTimer = StunTime;          // 1.5초 기절
                    Play(sHit);
                    FailOrder(MostUrgentOrder());  // 가장 급한 택배 1개를 잃음
                    break;
                }
            }
        }

        // 배송지는 게임이 자동으로 정해 준다. 플레이어는 이동해서 배송 버튼만 누르면 된다.
        if (DeliverKey()) TryDeliver();

        // 배송 제한시간 (배송지마다 따로 흐름)
        for (int i = orders.Count - 1; i >= 0; i--)
        {
            orders[i].timer -= dt;
            if (orders[i].timer <= 0) { Play(sFail); FailOrder(i); }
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

    bool CoinDoubleAvailable() { return !doubled && !spending && DummyIAP.IsReady && DummyIAP.Coins >= CoinDoubleCost; }

    // 카메라는 플레이어를 좌우로만 따라가고, 맵 끝에서는 멈춘다
    void LateUpdate()
    {
        // 가로 화면(PC)에서는 높이 기준으로 UI 크기를 맞춰 결과 카드가 잘리지 않게 한다
        if (uiScaler != null) uiScaler.matchWidthOrHeight = Screen.width > Screen.height ? 1f : 0.5f;
        // 버전 글자는 결과 카드와 겹치지 않게, 결과 화면에서는 숨긴다
        if (verText != null && resultPanel != null) verText.enabled = !resultPanel.activeSelf && !startPanel.activeSelf;   // 시작 화면에서는 손님 줄에 버전 표시
        // 결과 화면에 있는 동안 광고가 준비되거나 없어지면 2배 버튼도 따라서 켜고 끈다 (실습 8)
        if (doubleButton != null && resultPanel != null && resultPanel.activeSelf && DummyAds.Instance != null)
            doubleButton.SetActive(!doubled && DummyAds.Instance.IsRewardedReady());
        if (coinDoubleButton != null && resultPanel != null && resultPanel.activeSelf)
            coinDoubleButton.SetActive(CoinDoubleAvailable());

        if (cam == null || player == null) return;
        viewHalf = cam.orthographicSize * cam.aspect;
        float maxX = Mathf.Max(0f, MapHalfW - viewHalf);
        float cx = Mathf.Clamp(player.t.position.x, -maxX, maxX);
        cam.transform.position = new Vector3(cx, 0f, -10f);
        UpdateArrow(cx);
    }

    // 목적지가 화면 밖이면 화면 가장자리에 방향 화살표를 띄운다 (배송지마다 하나)
    void UpdateArrow(float cx)
    {
        float edgeX = viewHalf - 0.6f;
        for (int k = 0; k < MaxOrders; k++)
        {
            var arrow = arrows[k];
            if (arrow == null) continue;
            if (!playing || k >= orders.Count) { arrow.enabled = false; continue; }
            var o = orders[k];
            Vector2 hp = houses[o.house].t.position;
            float dx = hp.x - cx;
            if (Mathf.Abs(dx) <= edgeX) { arrow.enabled = false; continue; }

            arrow.enabled = true;
            float side = Mathf.Sign(dx);
            float bob = Mathf.PingPong(Time.time * 2f, 0.25f);
            float inset = k * 0.9f; // 두 화살표가 겹치지 않게 두 번째는 조금 안쪽
            arrow.transform.position = new Vector3(cx + side * (edgeX - inset - bob), hp.y, 0f);
            arrow.transform.rotation = Quaternion.Euler(0, 0, side > 0 ? 0f : 180f);
            arrow.color = Mathf.Clamp01(o.timer / o.limit) < 0.35f ? Red : Yellow;
        }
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
                g.color = (k == ready) ? Orange : new Color(Yellow.r, Yellow.g, Yellow.b, Mathf.Lerp(0.35f, 1f, pulse));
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
        }

        scoreText.text = "점수 " + score;
        timeText.text = Mathf.CeilToInt(timeLeft).ToString();
        timeText.color = timeLeft <= 10f ? Red : Color.white;
        float mult = ComboMultiplier();
        infoText.text = "배송 " + success + "\n콤보 " + combo + (mult > 1f ? "  x" + mult.ToString("0.#") : "");
        if (stunTimer > 0) hintText.text = "쿵! 급한 택배를 하나 잃어버렸다";
        else if (ready >= 0) hintText.text = "배송 버튼을 누르세요!";
        else if (orders.Count > 1) hintText.text = "배송지 2곳! 급한 곳부터 가세요";
        else hintText.text = "깜빡이는 배송지로 이동하세요";
        deliverImg.color = ready >= 0 ? Yellow : new Color(0.6f, 0.6f, 0.6f, 0.8f);
    }

    // ================= 결과 화면 =================
    void EndGame()
    {
        playing = false;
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
            "배송 성공  " + success + "건\n" +
            "배송 실패  " + fail + "건\n" +
            "최고 콤보  " + maxCombo + "\n" +
            "최고 기록  " + best + (doubled ? "  (점수 2배 적용)" : "") + "\n" +
            nextStar;
        resultPanel.SetActive(true);
        doubleButton.SetActive(!doubled && DummyAds.Instance.IsRewardedReady());   // 광고가 준비됐을 때만 (실습 8)
        coinDoubleButton.SetActive(CoinDoubleAvailable());                          // 코인이 충분할 때만 (13강 실습 9)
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
        hintText = MakeText(root, "", 22, TextAnchor.MiddleCenter, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -100));
        hintText.rectTransform.sizeDelta = new Vector2(0, 40);

        // 하단 조작 영역: 왼쪽 가상 스틱
        var stickBase = MakeImage("Stick", root, Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), new Vector2(110, 110), new Vector2(160, 160), new Color(1, 1, 1, 0.3f));
        var knob = MakeImage("Knob", stickBase.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(70, 70), new Color(1, 1, 1, 0.85f));
        knob.raycastTarget = false;
        stick = stickBase.gameObject.AddComponent<VirtualStick>();
        stick.knob = knob.rectTransform;

        // 하단 조작 영역: 오른쪽 배송 버튼
        deliverImg = MakeImage("DeliverButton", root, new Vector2(1, 0), new Vector2(1, 0), new Vector2(0.5f, 0.5f), new Vector2(-100, 110), new Vector2(150, 150), Yellow);
        var btn = deliverImg.gameObject.AddComponent<Button>();
        btn.onClick.AddListener(TryDeliver);
        MakeText(deliverImg.transform, "배송", 34, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;

        // 결과 화면
        var dim = MakeImage("ResultPanel", root, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0, 0, 0, 0.75f));
        resultPanel = dim.gameObject;
        var card = MakeImage("Card", dim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(380, 700), Hex("#FFF8EC"));
        var title = MakeText(card.transform, "배송 종료!", 40, TextAnchor.MiddleCenter, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -50));
        title.color = Hex("#3A2E22");
        starText = MakeText(card.transform, "", 48, TextAnchor.MiddleCenter, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -115));
        starText.color = Hex("#F5B700");
        resultText = MakeText(card.transform, "", 24, TextAnchor.UpperCenter, new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, -160));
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
        var again = MakeImage("RestartButton", card.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 30), new Vector2(220, 64), Blue);
        again.gameObject.AddComponent<Button>().onClick.AddListener(RestartWithAd);
        MakeText(again.transform, "다시 하기", 28, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        // 보상형 광고 버튼 (11강 실습 5). 다시 하기 버튼 바로 위, 받는 것을 글자에 적음
        var dbl = MakeImage("DoubleButton", card.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-88, 104), new Vector2(168, 52), Orange);
        dbl.gameObject.AddComponent<Button>().onClick.AddListener(WatchAdForDouble);
        MakeText(dbl.transform, "▶ 광고 보고 2배", 20, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;
        // 코인으로 점수 2배 (13강 실습 9). 광고 버튼 옆
        var cdb = MakeImage("CoinDoubleButton", card.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(88, 104), new Vector2(168, 52), Yellow);
        cdb.gameObject.AddComponent<Button>().onClick.AddListener(SpendCoinsForDouble);
        MakeText(cdb.transform, "코인 " + CoinDoubleCost + "개로 2배", 20, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero).color = Color.black;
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
        MakeText(sdim.transform, "1. 노랗게 깜빡이는 집이 배송지 (최대 2곳)\n2. 왼쪽 스틱으로 이동, 자동차 조심\n3. 도착하면 배송 버튼", 22, TextAnchor.MiddleCenter, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 40));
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
        var cBtn = MakeImage("CoinBuyButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-92, -318), new Vector2(170, 64), new Color(1, 1, 1, 0.9f));
        coinBuyButton = cBtn.gameObject.AddComponent<Button>();
        coinBuyButton.onClick.AddListener(BuyCoins);
        coinBuyText = MakeText(cBtn.transform, "", 19, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        coinBuyText.color = Color.black;
        var aBtn = MakeImage("NoAdsBuyButton", sdim.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(92, -318), new Vector2(170, 64), new Color(1, 1, 1, 0.9f));
        noAdsBuyButton = aBtn.gameObject.AddComponent<Button>();
        noAdsBuyButton.onClick.AddListener(BuyNoAds);
        noAdsBuyText = MakeText(aBtn.transform, "", 19, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero);
        noAdsBuyText.color = Color.black;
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

    bool RestartKey()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.R);
#endif
    }
}