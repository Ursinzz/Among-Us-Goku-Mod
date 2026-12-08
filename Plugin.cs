using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace GokuMod
{
    [BepInPlugin("com.goku.amongus.mod", "Goku Mod", "2.0.0")]
    public class GokuPlugin : BasePlugin
    {
        public static BepInEx.Logging.ManualLogSource L;
        public static ConfigEntry<bool> KillSemTeleporte;
        public static ConfigEntry<float> Cooldown;
        public static ConfigEntry<float> PeekSegundos;

        public override void Load()
        {
            L = Log;
            KillSemTeleporte = Config.Bind("Goku", "KillSemTeleporte", true,
                "true = a vitima morre sem voce teleportar ate ela. false = kill normal (voce teleporta).");
            Cooldown = Config.Bind("Goku", "CooldownSegundos", 15f, "Tempo de recarga do Kamehameha.");
            PeekSegundos = Config.Bind("Goku", "VisaoNoLocalSegundos", 2f,
                "Quantos segundos a sua visao vai ate o local da morte.");

            ClassInjector.RegisterTypeInIl2Cpp<GokuBehaviour>();
            var go = new GameObject("GokuModHost");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<GokuBehaviour>();
            Log.LogInfo("Goku Mod carregado (so funciona se voce for o dono da sala).");
        }
    }

    public class GokuBehaviour : MonoBehaviour
    {
        public GokuBehaviour(IntPtr ptr) : base(ptr) { }

        // Botao
        GameObject btnObj;
        KillButton btn;
        bool btnShown;
        float cooldownEnd;
        float nextTick;

        // Assets gerados por codigo (sem arquivos externos)
        Sprite icon;
        AudioClip blast;
        AudioSource audioSrc;

        // Lista de alvos
        bool menuOpen;

        // Visao no local da morte
        bool peeking;
        float peekEnd;
        Vector3 peekPos;
        Camera peekCam;
        FollowerCamera follower;
        bool shadowWasOn;

        // Raio visual (so na sua tela)
        LineRenderer beam;
        float beamEnd;
        Material beamMat;

        // ---------- Condicoes ----------
        static bool IsHostInGame()
        {
            try
            {
                var client = AmongUsClient.Instance;
                if (client == null || !client.AmHost) return false;   // SO O DONO DA SALA
                if (client.GameState != InnerNet.InnerNetClient.GameStates.Started) return false;
                if (ShipStatus.Instance == null) return false;
                if (MeetingHud.Instance != null) return false;
                var me = PlayerControl.LocalPlayer;
                if (me == null || me.Data == null || me.Data.IsDead) return false;
                return true;
            }
            catch { return false; }
        }

        // ---------- Loop leve: so roda 10x por segundo ----------
        void Update()
        {
            if (beam != null && Time.time > beamEnd)
            {
                UnityEngine.Object.Destroy(beam.gameObject);
                beam = null;
            }

            if (Time.time < nextTick) return;
            nextTick = Time.time + 0.1f;

            if (!IsHostInGame())
            {
                menuOpen = false;
                SetButtonVisible(false);
                return;
            }

            EnsureButton();
            if (btnObj == null) return;
            SetButtonVisible(true);

            // Fica ao lado do botao de kill
            var orig = HudManager.Instance.KillButton;
            btnObj.transform.position = orig.transform.position + new Vector3(-1.3f, 0f, 0f);

            float rem = cooldownEnd - Time.time;
            btn.SetCoolDown(rem > 0f ? rem : 0f, GokuPlugin.Cooldown.Value);
        }

        // Camera: so mexe enquanto a visao estiver no local da morte
        void LateUpdate()
        {
            if (!peeking) return;

            if (Time.time >= peekEnd || MeetingHud.Instance != null
                || AmongUsClient.Instance == null || ShipStatus.Instance == null)
            {
                EndPeek();
                return;
            }
            if (peekCam != null) peekCam.transform.position = peekPos;
        }

        // ---------- Botao estilo "kill" ----------
        void EnsureButton()
        {
            if (btnObj != null) return;
            var hud = HudManager.Instance;
            if (hud == null || hud.KillButton == null) return;

            try
            {
                var orig = hud.KillButton;

                if (icon == null)
                {
                    var os = orig.graphic != null ? orig.graphic.sprite : null;
                    float ppu = os != null ? 128f / os.bounds.size.x : 100f;
                    icon = MakeIcon(ppu);
                    blast = MakeBlast();
                }

                btnObj = UnityEngine.Object.Instantiate(orig.gameObject, hud.transform);
                btnObj.name = "GokuKamehamehaButton";
                btnObj.transform.localScale = orig.transform.lossyScale;
                btn = btnObj.GetComponent<KillButton>();

                btn.graphic.sprite = icon;

                var tr = btn.buttonLabelText.GetComponent<TextTranslatorTMP>();
                if (tr != null) tr.enabled = false;
                btn.buttonLabelText.text = "KAMEHAMEHA";
                btn.buttonLabelText.fontSize = btn.buttonLabelText.fontSize * 0.5f;

                var passive = btnObj.GetComponent<PassiveButton>();
                passive.OnClick = new Button.ButtonClickedEvent();
                passive.OnClick.AddListener((UnityAction)(() => OnButtonClick()));

                btnObj.SetActive(false);
                btnShown = false;
            }
            catch (Exception e)
            {
                GokuPlugin.L.LogError("GokuMod: falha ao criar botao: " + e);
                if (btnObj != null) UnityEngine.Object.Destroy(btnObj);
                btnObj = null;
            }
        }

        void SetButtonVisible(bool v)
        {
            if (btnObj == null || v == btnShown) return;
            btnObj.SetActive(v);
            btnShown = v;
        }

        void OnButtonClick()
        {
            if (!IsHostInGame()) return;
            if (Time.time < cooldownEnd) return;
            menuOpen = !menuOpen;
        }

        // ---------- Lista de jogadores (so desenha quando aberta) ----------
        void OnGUI()
        {
            if (!menuOpen) return;

            int rows = 0;
            foreach (var p in PlayerControl.AllPlayerControls)
                if (p != null && p.Data != null && !p.Data.Disconnected) rows++;

            float w = 300f, h = 70f + rows * 36f;
            float x = Screen.width - w - 20f;
            float y = Mathf.Max(10f, Screen.height - 170f - h);
            var panel = new Rect(x, y, w, h);
            GUI.Box(panel, "Escolha o alvo do Kamehameha");

            float yy = panel.y + 30f;
            foreach (var p in PlayerControl.AllPlayerControls)
            {
                if (p == null || p.Data == null || p.Data.Disconnected) continue;
                bool isMe = p.AmOwner;
                bool dead = p.Data.IsDead;
                GUI.enabled = !isMe && !dead;
                string txt = p.Data.PlayerName + (isMe ? " (voce)" : dead ? " (morto)" : "");
                if (GUI.Button(new Rect(panel.x + 10f, yy, w - 20f, 32f), txt))
                {
                    menuOpen = false;
                    Fire(p);
                    GUI.enabled = true;
                    return;
                }
                yy += 36f;
            }
            GUI.enabled = true;

            if (GUI.Button(new Rect(panel.x + 10f, yy, w - 20f, 28f), "Cancelar"))
                menuOpen = false;
        }

        // ---------- Acao ----------
        void Fire(PlayerControl target)
        {
            if (!IsHostInGame() || target == null || target.Data == null || target.Data.IsDead) return;

            var me = PlayerControl.LocalPlayer;
            cooldownEnd = Time.time + GokuPlugin.Cooldown.Value;

            Vector3 to = target.transform.position;

            DrawBeam(me.transform.position, to);
            PlaySound();

            try
            {
                if (GokuPlugin.KillSemTeleporte.Value)
                    target.RpcMurderPlayer(target, true);   // a vitima morre, ninguem teleporta
                else
                    me.RpcMurderPlayer(target, true);       // kill normal (teleporta)
            }
            catch (Exception e) { GokuPlugin.L.LogError("GokuMod: falha ao matar: " + e); }

            StartPeek(to);
        }

        // ---------- Visao teleportada so para voce ----------
        void StartPeek(Vector3 pos)
        {
            try
            {
                var main = Camera.main;
                if (main == null) return;
                var f = main.GetComponent<FollowerCamera>();
                if (f == null) return;

                if (peeking) EndPeek();

                peekCam = main;
                follower = f;
                follower.enabled = false;
                peekPos = new Vector3(pos.x, pos.y, main.transform.position.z);
                main.transform.position = peekPos;

                // Tira a escuridao da sua visao para voce enxergar o local
                var sq = HudManager.Instance.ShadowQuad;
                shadowWasOn = sq != null && sq.gameObject.activeSelf;
                if (shadowWasOn) sq.gameObject.SetActive(false);

                peekEnd = Time.time + GokuPlugin.PeekSegundos.Value;
                peeking = true;
            }
            catch (Exception e) { GokuPlugin.L.LogError("GokuMod: falha na visao: " + e); }
        }

        void EndPeek()
        {
            peeking = false;
            try
            {
                if (follower != null) follower.enabled = true;
                var hud = HudManager.Instance;
                if (shadowWasOn && hud != null && hud.ShadowQuad != null)
                    hud.ShadowQuad.gameObject.SetActive(true);
            }
            catch { }
            follower = null;
            peekCam = null;
        }

        // ---------- Raio ----------
        void DrawBeam(Vector3 a, Vector3 b)
        {
            try
            {
                if (beam != null) UnityEngine.Object.Destroy(beam.gameObject);
                var go = new GameObject("KamehamehaBeam");
                beam = go.AddComponent<LineRenderer>();
                beam.positionCount = 2;
                beam.SetPosition(0, new Vector3(a.x, a.y, -5f));
                beam.SetPosition(1, new Vector3(b.x, b.y, -5f));
                beam.startWidth = 0.45f;
                beam.endWidth = 0.25f;
                if (beamMat == null) beamMat = new Material(Shader.Find("Sprites/Default"));
                beam.material = beamMat;
                beam.startColor = new Color(0.4f, 0.8f, 1f, 0.95f);
                beam.endColor = new Color(1f, 1f, 1f, 0.95f);
                beamEnd = Time.time + 0.6f;
            }
            catch { }
        }

        // ---------- Som (gerado por codigo) ----------
        void PlaySound()
        {
            try
            {
                if (blast == null) return;
                if (audioSrc == null)
                {
                    audioSrc = gameObject.AddComponent<AudioSource>();
                    audioSrc.spatialBlend = 0f;
                    audioSrc.playOnAwake = false;
                }
                audioSrc.PlayOneShot(blast, 0.9f);
            }
            catch { }
        }

        static AudioClip MakeBlast()
        {
            const int rate = 44100;
            const float dur = 1.5f;
            int n = (int)(rate * dur);
            var data = new float[n];
            var rnd = new System.Random(7);
            double ph = 0, ph2 = 0;

            for (int i = 0; i < n; i++)
            {
                float t = i / (float)rate;
                float k = t / dur;

                // "Haaa!": tom grave que cai + chiado de energia
                double f = 260.0 - 190.0 * k;
                ph += 2.0 * Math.PI * f / rate;
                double f2 = 90.0 - 40.0 * k;
                ph2 += 2.0 * Math.PI * f2 / rate;

                float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
                float attack = Mathf.Clamp01(t / 0.02f);
                float env = attack * (float)Math.Exp(-3.0 * k);

                float s = ((float)Math.Sin(ph) * 0.45f
                         + (float)Math.Sin(ph2) * 0.45f
                         + noise * 0.30f * (1f - k)) * env;

                data[i] = Mathf.Clamp(s, -1f, 1f);
            }

            var clip = AudioClip.Create("kamehameha", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        // ---------- Icone do botao (desenhado por codigo) ----------
        static Sprite MakeIcon(float ppu)
        {
            const int S = 128;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);

            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    float px = x - 63.5f, py = y - 63.5f;

                    // quadrado com cantos arredondados
                    float qx = Mathf.Abs(px) - 42f, qy = Mathf.Abs(py) - 42f;
                    float mx = Mathf.Max(qx, 0f), my = Mathf.Max(qy, 0f);
                    float d = Mathf.Sqrt(mx * mx + my * my) + Mathf.Min(Mathf.Max(qx, qy), 0f) - 20f;
                    float a = Mathf.Clamp01(0.5f - d);
                    if (a <= 0f) { tex.SetPixel(x, y, new Color(0f, 0f, 0f, 0f)); continue; }

                    // fundo azul escuro em degrade
                    float g = y / (float)S;
                    float r = 0.05f + 0.05f * g, gr = 0.12f + 0.20f * g, b = 0.30f + 0.30f * g;

                    // borda clara
                    if (d > -5f) { r = 0.55f; gr = 0.85f; b = 1f; }

                    // bola de energia (esquerda) e raio (para a direita)
                    float bx = x - 44f, by = y - 64f;
                    float br = Mathf.Sqrt(bx * bx + by * by);
                    float glow = Mathf.Exp(-br / 18f);

                    float beamV = 0f;
                    if (x > 44f)
                    {
                        float h = Mathf.Abs(y - 64f);
                        float w = 9f + (x - 44f) * 0.04f;
                        beamV = Mathf.Clamp01(1f - h / w) * Mathf.Clamp01(1.35f - (x - 44f) / 110f);
                    }

                    float add = Mathf.Max(glow * 0.9f, beamV * 0.9f);
                    r = Mathf.Lerp(r, 0.6f, add);
                    gr = Mathf.Lerp(gr, 0.9f, add);
                    b = Mathf.Lerp(b, 1f, add);

                    float core = Mathf.Clamp01((14f - br) / 2f);
                    r = Mathf.Lerp(r, 1f, core);
                    gr = Mathf.Lerp(gr, 1f, core);
                    b = Mathf.Lerp(b, 1f, core);

                    tex.SetPixel(x, y, new Color(r, gr, b, a));
                }
            }

            tex.Apply();
            tex.filterMode = FilterMode.Bilinear;
            return Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), ppu);
        }
    }
}
