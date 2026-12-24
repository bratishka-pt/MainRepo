using System.Net;
using System.Net.Sockets;
using UnityEngine;
using UnityEngine.Networking;

namespace ColonyPrototype
{
    public sealed partial class ColonyHud
    {
        private enum NetworkPage { Room, Internet, Lan }
        private NetworkPage networkPage;
        private string roomInput = "";
        private System.Collections.Generic.List<string> roomAddresses;
        private int roomIndex;
        private bool viaTailscale = true;
        private string tailAddress = "", publicAddress = "", externalPort = "";
        private string invitationText = "", ipNotice = "";
        private string onlinePort = "7788";
        private float copiedUntil, portalCopiedUntil;
        private Vector2 sessionScroll;
        private UnityWebRequest ipLookup;

        private void SwitchNetwork(NetworkPage page)
        {
            networkPage = page;
            creating = false;
            sessionScroll = Vector2.zero;
            CancelLookup();
            GUI.FocusControl(null);
        }

        internal void CancelLookup()
        {
            if (ipLookup != null)
            {
                ipLookup.Abort();
                ipLookup.Dispose();
                ipLookup = null;
            }
            ipNotice = "";
        }

        private void LookupAddress()
        {
            CancelLookup();
            ipLookup = UnityWebRequest.Get("https://api.ipify.org/");
            ipLookup.timeout = 7;
            ipLookup.redirectLimit = 0;
            ipLookup.SendWebRequest();
        }

        internal void PollLookup()
        {
            if (ipLookup == null || !ipLookup.isDone) return;
            string result = ipLookup.result == UnityWebRequest.Result.Success ? ipLookup.downloadHandler.text?.Trim() : "";
            ipLookup.Dispose();
            ipLookup = null;
            if (IPAddress.TryParse(result, out IPAddress ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
                ColonyInvite.ValidHost(result, false))
            {
                publicAddress = ip.ToString();
                ipNotice = "Адрес определён. Доступность порта не проверялась.";
            }
            else ipNotice = "Не удалось получить адрес. Введите его вручную или используйте Tailscale.";
        }

        private void DrawRoomMenu(ColonyRuntime game)
        {
            GUILayout.Space(6);
            if (!creating)
            {
                GUILayout.Label("Создайте комнату на этом ПК. Для друга из другой сети откройте интернет-доступ в комнате.", body);
                if (GUILayout.Button("Создать комнату", button, GUILayout.Height(38)))
                    pendingAction = () =>
                    {
                        roomAddresses = ColonyRoom.Addresses();
                        roomIndex = 0;
                        copiedUntil = portalCopiedUntil = 0;
                        creating = true;
                        sessionScroll = Vector2.zero;
                    };
                GUILayout.Space(10);
                GUILayout.Label("Войти по коду", heading);
                GUILayout.BeginHorizontal();
                roomInput = GUILayout.PasswordField(roomInput, '•', ColonyInvite.MaxLength, GUILayout.Height(29));
                if (GUILayout.Button("Вставить", splitButton, GUILayout.Width(90)))
                    pendingAction = () =>
                    {
                        string clip = GUIUtility.systemCopyBuffer?.Trim() ?? "";
                        roomInput = clip.Length <= ColonyInvite.MaxLength ? clip : "";
                        GUI.FocusControl(null);
                    };
                GUILayout.EndHorizontal();
                bool valid = ColonyInvite.TryPortal(roomInput, out ColonyInvite invite) || ColonyRoom.TryParse(roomInput, out invite);
                if (valid) GUILayout.Label(invite.ViaPortal ? "Интернет · временная комната Cloudflare" : "Локальный сервер · " + invite.Endpoint, positive);
                else if (roomInput.Length > 0) GUILayout.Label("Вставьте интернет-код ARG2 целиком или пять групп локального кода.", alert);
                else GUILayout.Label("Скопируйте код комнаты у хоста. Второму игроку достаточно игры.", quiet);
                bool enabled = GUI.enabled;
                GUI.enabled = enabled && valid;
                if (GUILayout.Button("Подключиться", button, GUILayout.Height(35)))
                    pendingAction = () => { roomInput = ""; sessionScroll = Vector2.zero; game.JoinOnline(invite); };
                GUI.enabled = enabled;
                return;
            }

            GUILayout.Label("Сервер на этом ПК", heading);
            GUILayout.Label("Сервер комнат должен быть запущен на компьютере хоста. Выберите адрес для локального входа.", body);
            string addressForRoom = roomAddresses[roomIndex];
            bool singlePC = addressForRoom == "127.0.0.1";
            GUILayout.BeginHorizontal();
            if (roomAddresses.Count > 1 && GUILayout.Button("‹", button, GUILayout.Width(38)))
                pendingAction = () => roomIndex = (roomIndex + roomAddresses.Count - 1) % roomAddresses.Count;
            GUILayout.Label(singlePC ? "На этом ПК" : "Моя сеть · " + addressForRoom, actionText, GUILayout.Height(32));
            if (roomAddresses.Count > 1 && GUILayout.Button("›", button, GUILayout.Width(38)))
                pendingAction = () => roomIndex = (roomIndex + 1) % roomAddresses.Count;
            GUILayout.EndHorizontal();
            GUILayout.Label(singlePC ? "Локальный код работает на этом ПК. После создания комнаты можно открыть вход через интернет." :
                "Для этой сети хватит локального кода. Для другой сети можно открыть вход через интернет.", quiet);
            if (GUILayout.Button("Обновить список сетей", splitButton))
                pendingAction = () => { roomAddresses = ColonyRoom.Addresses(); roomIndex = 0; };
            GUILayout.Space(4);
            GUILayout.Label("Выберите свою роль", body);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Администрация", button)) Create(ColonyRole.Civilian);
            if (GUILayout.Button("Министр обороны", button)) Create(ColonyRole.Military);
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Назад", splitButton)) pendingAction = () => SwitchNetwork(NetworkPage.Room);

            void Create(ColonyRole role)
            {
                pendingAction = () =>
                {
                    game.HostRoom(addressForRoom, role);
                    creating = !game.IsInGame;
                    sessionScroll = Vector2.zero;
                };
            }
        }

        private void DrawLanMenu(ColonyRuntime game)
        {
            if (!creating)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("IPv4 хоста", body, GUILayout.Width(90f));
                address = GUILayout.TextField(address, 64);
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label("Порт", body, GUILayout.Width(90f));
            portText = GUILayout.TextField(portText, 5);
            GUILayout.EndHorizontal();

            bool validPort = int.TryParse(portText, out int port) && port > 0 && port <= 65535;
            bool wasEnabled = GUI.enabled;
            if (creating)
            {
                GUILayout.Label("Выберите свою роль для создания сессии", quiet);
                GUI.enabled = wasEnabled && validPort;
                if (GUILayout.Button("Администрация", button))
                    pendingAction = () => { creating = false; game.StartHost(port, ColonyRole.Civilian); };
                if (GUILayout.Button("Министр обороны", button))
                    pendingAction = () => { creating = false; game.StartHost(port, ColonyRole.Military); };
                GUI.enabled = wasEnabled;
                if (GUILayout.Button("Назад", button))
                    pendingAction = () => creating = false;
            }
            else
            {
                if (GUILayout.Button("Создать сессию", button))
                    pendingAction = () => creating = true;
                GUI.enabled = wasEnabled && validPort && !string.IsNullOrWhiteSpace(address);
                if (GUILayout.Button("Подключиться", button))
                    pendingAction = () => game.Join(address.Trim(), port);
                GUI.enabled = wasEnabled;
                GUILayout.Label("При подключении вы получите свободную роль.", quiet);
            }
            if (!validPort)
                GUILayout.Label("Диапазон портов — 1–65535.", alert);
        }

        private void DrawOnlineMenu(ColonyRuntime game)
        {
            bool enabled = GUI.enabled;
            if (!creating)
            {
                GUILayout.Space(5);
                if (GUILayout.Button("Создать интернет-сессию", button, GUILayout.Height(36)))
                    pendingAction = () =>
                    {
                        creating = true;
                        tailAddress = ColonyInvite.FindTailscale();
                        sessionScroll = Vector2.zero;
                        copiedUntil = 0;
                    };
                GUILayout.Space(8);
                GUILayout.Label("Войти по приглашению", heading);
                GUILayout.Label("Попросите хоста скопировать приглашение из игры. Вторая роль назначится автоматически.", body);
                GUILayout.BeginHorizontal();
                invitationText = GUILayout.PasswordField(invitationText, '•', ColonyInvite.MaxLength, GUILayout.Height(29));
                if (GUILayout.Button("Вставить", splitButton, GUILayout.Width(90)))
                    pendingAction = () =>
                    {
                        string clip = GUIUtility.systemCopyBuffer?.Trim() ?? "";
                        invitationText = clip.Length <= ColonyInvite.MaxLength ? clip : "";
                        GUI.FocusControl(null);
                    };
                GUILayout.EndHorizontal();
                bool valid = ColonyInvite.TryParse(invitationText, out ColonyInvite invite);
                if (valid)
                {
                    GUILayout.Label(invite.ViaPortal ? "Интернет · временная комната Cloudflare" :
                        (invite.Tailscale ? "Tailscale · " : "Прямое соединение · ") + invite.Endpoint, positive);
                    if (invite.Tailscale)
                        GUILayout.Label("Включите Tailscale. Если вы в разных сетях Tailscale, сначала примите доступ к компьютеру хоста.", quiet);
                }
                else if (invitationText.Length > 0) GUILayout.Label("Вставьте приглашение из игры целиком. Поддерживаются ARG1 и ARG2.", alert);
                GUI.enabled = enabled && valid;
                if (GUILayout.Button("Подключиться", button, GUILayout.Height(34)))
                    pendingAction = () => { invitationText = ""; sessionScroll = Vector2.zero; game.JoinOnline(invite); };
                GUI.enabled = enabled;
                return;
            }

            GUILayout.Label("Как подключится второй игрок", heading);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button((viaTailscale ? "• " : "") + "Tailscale", splitButton))
                pendingAction = () => { CancelLookup(); viaTailscale = true; };
            if (GUILayout.Button((viaTailscale ? "" : "• ") + "Напрямую", splitButton))
                pendingAction = () => viaTailscale = false;
            GUILayout.EndHorizontal();
            if (viaTailscale)
            {
                GUILayout.Label("Подходит для двух домашних сетей без настройки роутера. Оба игрока устанавливают Tailscale.", body);
                GUILayout.Label("В Machines откройте меню своего ПК → Share и дайте доступ только другу. Если вы уже в общей сети Tailscale, пропустите этот шаг.", quiet);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Скачать Tailscale", splitButton))
                    pendingAction = () => Application.OpenURL("https://tailscale.com/download");
                if (GUILayout.Button("Открыть Machines", splitButton))
                    pendingAction = () => Application.OpenURL("https://console.tailscale.com/admin/machines");
                GUILayout.EndHorizontal();
                GUILayout.Label("IPv4 этого ПК в Tailscale", body);
                GUILayout.BeginHorizontal();
                tailAddress = GUILayout.TextField(tailAddress, 15, GUILayout.Height(27));
                if (GUILayout.Button("Обновить", splitButton, GUILayout.Width(100)))
                    pendingAction = () => tailAddress = ColonyInvite.FindTailscale();
                GUILayout.EndHorizontal();
                if (!ColonyInvite.ValidHost(tailAddress.Trim(), true))
                    GUILayout.Label("Включите Tailscale и нажмите «Обновить» или вставьте его адрес вида 100.x.x.x.", alert);
            }
            else
            {
                GUILayout.Label("Нужен доступный извне TCP-порт. Подойдут публичный IPv4, IPv6 или домен с IPv4. За домашним роутером направьте внешний порт на локальный порт ПК.", body);
                GUILayout.Label("Если провайдер использует общий адрес (CGNAT), выберите Tailscale.", quiet);
                GUILayout.BeginHorizontal();
                GUI.enabled = enabled && ipLookup == null;
                publicAddress = GUILayout.TextField(publicAddress, 253, GUILayout.Height(27));
                if (GUILayout.Button(ipLookup == null ? "Узнать IPv4 · ipify.org" : "Получение адреса…", splitButton, GUILayout.Width(168)))
                    pendingAction = LookupAddress;
                GUI.enabled = enabled;
                GUILayout.EndHorizontal();
                if (ipNotice.Length > 0) GUILayout.Label(ipNotice, quiet);
                if (!ColonyInvite.ValidHost(publicAddress.Trim(), false))
                    GUILayout.Label("Введите адрес без порта. IPv6 укажите без квадратных скобок.", alert);
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Порт игры · TCP", body, GUILayout.Width(116));
            onlinePort = GUILayout.TextField(onlinePort, 5, GUILayout.Width(70));
            if (!viaTailscale)
            {
                GUILayout.Label("Внешний порт", body, GUILayout.Width(112));
                externalPort = GUILayout.TextField(externalPort, 5, GUILayout.Width(70));
            }
            GUILayout.EndHorizontal();
            if (!viaTailscale)
                GUILayout.Label("Оставьте внешний порт пустым, если он совпадает с портом игры.", quiet);
            bool localOk = ValidPort(onlinePort, out int local);
            bool remoteOk = ValidPort(viaTailscale || externalPort.Length == 0 ? onlinePort : externalPort, out int remote);
            string endpoint = (viaTailscale ? tailAddress : publicAddress).Trim();
            if (!localOk || !remoteOk) GUILayout.Label("Допустимы порты от 1 до 65535.", alert);
            GUILayout.Label("Выберите свою роль и создайте сессию", body);
            GUI.enabled = enabled && localOk && remoteOk && ipLookup == null && ColonyInvite.ValidHost(endpoint, viaTailscale);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Администрация", button)) Start(ColonyRole.Civilian);
            if (GUILayout.Button("Министр обороны", button)) Start(ColonyRole.Military);
            GUILayout.EndHorizontal();
            GUI.enabled = enabled;
            if (GUILayout.Button("Назад", splitButton)) pendingAction = () => SwitchNetwork(NetworkPage.Internet);

            void Start(ColonyRole role)
            {
                pendingAction = () =>
                {
                    game.HostOnline(local, remote, endpoint, viaTailscale, role);
                    creating = !game.IsInGame;
                    sessionScroll = Vector2.zero;
                };
            }
        }

        private static bool ValidPort(string input, out int port) =>
            int.TryParse(input, out port) && port > 0 && port <= 65535;

        private void DrawPortalControls(ColonyRuntime game, bool inPause)
        {
            ColonyPublicRoom portal = game.PublicRoom;
            GUILayout.Space(5);
            if (portal.Running)
            {
                bool open = portal.Code != null;
                GUILayout.Label(portal.Notice, open ? positive : body);
                if (open && !inPause)
                {
                    if (GUILayout.Button(Time.unscaledTime < portalCopiedUntil ? "Интернет-код скопирован" : "Скопировать интернет-код",
                        button, GUILayout.Height(36)))
                        pendingAction = () => { GUIUtility.systemCopyBuffer = portal.Code; portalCopiedUntil = Time.unscaledTime + 3f; };
                    GUILayout.Label("Передайте код ARG2 лично другу. В меню «Комната по коду» он нажимает «Вставить» и «Подключиться».", body);
                }
                if (inPause && open) GUILayout.Label("Закрытие доступа отключит удалённого гостя.", quiet);
                if (GUILayout.Button(open ? "Закрыть интернет-доступ" : "Отменить открытие", splitButton))
                    pendingAction = () => portal.Stop("Интернет-доступ закрыт. Локальная комната сохранена.");
            }
            else if (!inPause && game.RoomRegistered)
            {
                if (!string.IsNullOrEmpty(portal.Notice)) GUILayout.Label(portal.Notice, alert);
                if (!portal.Confirming)
                {
                    GUILayout.Label("Друг в другой сети", heading);
                    if (GUILayout.Button("Открыть доступ через интернет", button, GUILayout.Height(36)))
                        pendingAction = () => { portal.Confirming = true; portalCopiedUntil = 0; };
                }
                else
                {
                    GUILayout.Label("Открыть доступ к этой комнате через Cloudflare?", heading);
                    GUILayout.Label("При первом запуске хост скачает cloudflared.exe с GitHub и проверит файл. Игровые данные пойдут через Cloudflare. Адрес временный, вход только по коду. Гостю достаточно игры.", body);
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Подтвердить и открыть", button)) pendingAction = game.OpenPublicRoom;
                    if (GUILayout.Button("Отмена", button)) pendingAction = () => portal.Confirming = false;
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.Space(5);
        }

        private void DrawOnlineLobby(ColonyRuntime game)
        {
            ColonyInvite invite = game.OnlineInvite;
            GUILayout.Label(game.NetworkName + (game.InternetHost ? " · хост" : " · второй игрок"), heading);
            GUILayout.Label(invite.ViaPortal ? "Временная комната через Cloudflare" :
                (invite.LocalRoom ? "Локальный сервер · " : invite.Tailscale ? "Tailscale · " : "Прямое соединение · ") + invite.Endpoint, body);
            if (game.InternetHost)
            {
                string role = game.Role == ColonyRole.Civilian ? "Администрация" : "Министр обороны";
                GUILayout.Label("Ваша роль · " + role, positive);
                if (invite.LocalRoom && !game.RoomRegistered)
                {
                    GUILayout.Label("Ожидаем сервер комнат. Если он выключен, запустите Start.cmd в папке сервера на этом ПК.", alert);
                }
                else
                {
                    if (invite.LocalRoom)
                    {
                        GUILayout.Label(invite.RoomCode, clockText, GUILayout.Height(31));
                        GUILayout.Label("Этот код подходит для локального подключения.", quiet);
                    }
                    else GUILayout.Label("Отправьте приглашение только второму игроку. Он открывает «Интернет» → «Вставить» → «Подключиться».", body);
                    string copy = invite.LocalRoom ? "Скопировать локальный код" : "Скопировать приглашение";
                    if (GUILayout.Button(Time.unscaledTime < copiedUntil ? (invite.LocalRoom ? "Локальный код скопирован" : "Скопировано") : copy, button, GUILayout.Height(38)))
                        pendingAction = () => { GUIUtility.systemCopyBuffer = invite.Encode(); copiedUntil = Time.unscaledTime + 3f; };
                }
                if (invite.LocalRoom) DrawPortalControls(game, false);
                GUILayout.Label("До входа напарника время остановлено. При разрыве соединения он может вернуться по тому же приглашению.", quiet);
                if (GUILayout.Button("Сохранить или загрузить мир", splitButton))
                    pendingAction = game.OpenEscapeMenu;
            }
            else if (game.InternetFinished)
            {
                GUILayout.Label(invite.ViaPortal
                    ? "Попросите хоста проверить доступ. После повторного открытия нужен новый интернет-код ARG2."
                    : invite.LocalRoom
                    ? "Проверьте код и сеть. Для игры из другой сети попросите интернет-код ARG2."
                    : invite.Tailscale
                    ? "Убедитесь, что оба ПК подключены к Tailscale, а у вас есть доступ к ПК хоста."
                    : "Проверьте публичный адрес, доступность TCP-порта и приглашение. Можно создать новую сессию через Tailscale.", body);
                if (GUILayout.Button("Подключиться снова", button))
                    pendingAction = () => game.JoinOnline(invite);
            }
            if (game.InternetSyncing)
                GUILayout.Label("Загружаем общий мир. Игра продолжится, когда оба игрока будут готовы.", positive);
            if (GUILayout.Button(game.InternetHost ? "Закрыть сессию и выйти в меню" : "В меню", splitButton))
                pendingAction = game.Leave;
        }
    }
}
