using PromVesServer.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace PromVesServer.Service
{
    // Сервис предназначен для создания TCP серверов: отправка веса (5002),
    // кода АЦП (5003), результатов динамического взвешивания (5004),
    // команд видеозаписи и фотографии (5005), а также данных распознавания (5006) и порт отправки данных распознавания(5007).
    public class TcpServerService
    {
        // Максимальное время ожидания, за которое камера должна сделать фотографию.
        private static readonly TimeSpan PhotoCaptureTimeout = TimeSpan.FromSeconds(30);
        private const string PhotoCommandName = "CapturePhoto";

        private readonly ILogger<TcpServerService> _logger;
        private readonly CounterStorageService _storage;
        // Общий singleton-статус используется TCP-сервисом и сервисом камеры.
        private readonly CameraStatusVideo _cameraStatusVideo;
        // Статус запроса на создание одной фотографии в папку PhotoWagon.
        private readonly CameraStatusPhoto _cameraStatusPhoto;
        // Singleton-хранилище завершённых результатов вагонов.
        private readonly RailcarWeightStorageService _railcarWeightStorage;

        private readonly CounterStoragePNService _storageCalibration;
        private TcpListener? _listener;

        private TcpListener? _listenerPN;
        private TcpListener? _listenerVideo;
        private TcpListener? _listenerDynamicWeight;
        private TcpListener? _listenerRecognition;
        private TcpListener? _listenerRecognitionResult;
        private int Port = 5002; // Порт текущих значений обычного взвешивания.
        private int PortPN = 5003; // Порт сервера кодов АЦП.
        private int PortVideo = 5005; // Порт команд видеозаписи, фотографии и распознавания.
        private int PortDynamicWeight = 5004; // Порт итогов динамического взвешивания.
        private int PortRecognition = 5006; // Порт входящих данных распознавания.
        private int PortRecognitionResult = 5007; // Порт отправки данных распознавания.

        // Путь к приложению распознавания вагонов, которым управляет порт 5005.
        private const string RecognitionWagonPath =
            @"C:\PromVesNew\PromVesRecognitionWagon\Wagon.exe";
        private readonly SemaphoreSlim _recognitionWagonLock = new(1, 1);
        private Process? _recognitionWagonProcess;

        // Общий список данных распознавания, полученных от TCP-клиентов.
        private readonly List<RecognitionData> _recognitionData = [];
        private readonly object _recognitionDataLock = new();
        //протокол
        private readonly string _protocol;
        // Буфер сообщений для клиента порта 5007. Он сохраняет сообщения,
        // если клиент подключится позже или временно переподключается.
        private readonly Channel<RecognitionData> _recognitionResultChannel =
            Channel.CreateUnbounded<RecognitionData>();

        // Возвращает копию списка, чтобы внешний код не изменял его во время записи.
        public IReadOnlyList<RecognitionData> GetRecognitionData()
        {
            lock (_recognitionDataLock)
            {
                return _recognitionData.ToList();
            }
        }
        public TcpServerService(
            ILogger<TcpServerService> logger,
            CounterStorageService storage,
            CounterStoragePNService storageCalibration,
            CameraStatusVideo cameraStatusVideo,
            CameraStatusPhoto cameraStatusPhoto,
            RailcarWeightStorageService railcarWeightStorage,
            string protocol)
        { 
            _logger = logger;
            _storage = storage;
            _storageCalibration = storageCalibration;
            _cameraStatusVideo = cameraStatusVideo;
            _cameraStatusPhoto = cameraStatusPhoto;
            _railcarWeightStorage = railcarWeightStorage;
            _protocol = protocol;
        }
        //запуск сервера отправки данных веса на клиент
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                // Получаем локальный IP и запускаем сервер веса.
                IPAddress ipAddress = GetLocalIPAddress();
                _listener = new TcpListener(ipAddress, Port);
                _listener.Start();

                _logger.LogInformation("TCP сервер запущен: {ip}:{port}", ipAddress, Port);

                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken);

                        await HandleClientAsync(client, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Ошибка TCP сервера");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Запуск TCP-сервера веса отменён.");
            }
            catch (SocketException ex)
            {
                _logger.LogError(ex, "Не удалось запустить TCP-сервер веса на порту {Port}", Port);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка запуска TCP-сервера веса");
            }
            finally
            {
                // Останавливаем именно listener сервера веса.
                _listener?.Stop();
                _listener = null;
                _logger.LogInformation("TCP сервер веса остановлен");
            }
        }
        //отправка данных веса на клиент
        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            try
            {
                IPEndPoint? remote = client.Client.RemoteEndPoint as IPEndPoint;
                NetworkStream stream = client.GetStream();

                while (!cancellationToken.IsCancellationRequested)
                {
                    if (_protocol == "DigitalSensor")
                    {
                        // Формируем строку с текущим весом и отправляем её клиенту.
                        //закомментированно для теста
                        //byte[] buffer = Encoding.UTF8.GetBytes(_storage.GetDigitalSensorMessage() + "\n"); 
                        byte[] buffer = Encoding.UTF8.GetBytes(_storage.GetMessage() + "\n");
                        await stream.WriteAsync(buffer, cancellationToken);

                        //_logger.LogInformation("Сообщение отправлено");

                        await Task.Delay(200, cancellationToken);
                    }
                    else 
                    {
                        // Формируем строку с текущим весом и отправляем её клиенту.
                        byte[] buffer = Encoding.UTF8.GetBytes(_storage.GetMessage() + "\n");

                        await stream.WriteAsync(buffer, cancellationToken);

                        //_logger.LogInformation("Сообщение отправлено");

                        await Task.Delay(200, cancellationToken);
                    }
                }
                
            }
            catch (OperationCanceledException)
            {
                // Отмена передачи при остановке приложения является штатной
                // ситуацией и не должна записываться как ошибка.
                _logger.LogDebug("Передача данных веса TCP-клиенту остановлена.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка отправки");
            }
            finally
            {
               client.Close();
            }
        }

        // Запускает отдельный TCP-сервер результатов динамического взвешивания.
        // Клиент подключается к порту 5004 и получает JSON с последним вагоном
        // из общего RailcarWeightStorageService. Хранилище само уведомляет
        // обработчик клиента, когда результат заменён новым.
        public async Task StartDynamicWeightAsync(CancellationToken cancellationToken)
        {
            try
            {
                IPAddress ipAddress = GetLocalIPAddress();
                _listenerDynamicWeight = new TcpListener(ipAddress, PortDynamicWeight);
                _listenerDynamicWeight.Start();

                _logger.LogInformation(
                    "TCP сервер динамического взвешивания запущен: {ip}:{port}",
                    ipAddress,
                    PortDynamicWeight);

                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        // Обработчик обслуживает одно соединение до EndDynamic,
                        // отключения клиента или остановки приложения. После его
                        // завершения цикл принимает следующее соединение.
                        TcpClient client = await _listenerDynamicWeight.AcceptTcpClientAsync(cancellationToken);
                        await HandleDynamicWeightClientAsync(client, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Ошибка TCP-сервера динамического взвешивания");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Запуск TCP-сервера динамического взвешивания отменён.");
            }
            catch (SocketException ex)
            {
                _logger.LogError(
                    ex,
                    "Не удалось запустить TCP-сервер динамического взвешивания на порту {Port}",
                    PortDynamicWeight);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка запуска TCP-сервера динамического взвешивания");
            }
            finally
            {
                _listenerDynamicWeight?.Stop();
                _listenerDynamicWeight = null;
                _logger.LogInformation("TCP сервер динамического взвешивания остановлен");
            }
        }

        // Принимает команды клиента и отправляет результаты только после обновления
        // хранилища. Команда EndDynamic завершает текущее TCP-соединение.
        private async Task HandleDynamicWeightClientAsync(
            TcpClient client,
            CancellationToken cancellationToken)
        {
            // Один токен управляет всеми задачами конкретного клиента:
            // отправкой результатов, чтением EndDynamic и мониторингом сокета.
            // Отмена любого из этих сценариев должна завершить всё соединение.
            using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task? receiveTask = null;
            Task? monitorTask = null;

            try
            {
                NetworkStream stream = client.GetStream();
                CancellationToken connectionToken = connectionCts.Token;
                // Отправка результата и ответа Pong может происходить из разных
                // задач. Один lock на запись не допускает перемешивания байтов
                // двух сообщений в одном TCP-потоке.
                using var writeLock = new SemaphoreSlim(1, 1);
                var resultUpdated = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);

                void OnResultUpdated(RailcarWeightResult _)
                {
                    resultUpdated.TrySetResult(true);
                }

                async Task SendMessageAsync(string message, CancellationToken token)
                {
                    await writeLock.WaitAsync(token);
                    try
                    {
                        byte[] messageBytes = Encoding.UTF8.GetBytes(message);
                        await stream.WriteAsync(messageBytes, token);
                    }
                    finally
                    {
                        writeLock.Release();
                    }
                }

                async Task SendLatestResultAsync()
                {
                    var railcars = _railcarWeightStorage.GetAll();
                    if (railcars.Count == 0)
                    {
                        return;
                    }

                    var message = JsonSerializer.Serialize(railcars) + "\n";
                    _logger.LogInformation("Сообщение: "+ message.ToString());
                    await SendMessageAsync(message, connectionToken);
                }

                Task SendPongAsync(CancellationToken token) =>
                    SendMessageAsync("Pong\n", token);

                // Приём команд и проверка сокета работают параллельно с отправкой
                // результатов. Поэтому клиент может отправить EndDynamic даже в
                // момент ожидания нового результата в хранилище.
                receiveTask = ReceiveDynamicCommandAsync(stream, connectionCts, SendPongAsync);
                monitorTask = MonitorDynamicConnectionAsync(client, connectionCts);

                _railcarWeightStorage.ResultUpdated += OnResultUpdated;
                try
                {
                    // При подключении старый результат не отправляется повторно.
                    // Клиент получает данные только после нового ResultUpdated.
                    while (!connectionToken.IsCancellationRequested)
                    {
                        // Событие не теряется, если результат обновился во время
                        // отправки: завершённый TaskCompletionSource сохранит
                        // уведомление до следующего ожидания.
                        await resultUpdated.Task.WaitAsync(connectionToken);
                        resultUpdated = new TaskCompletionSource<bool>(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        await SendLatestResultAsync();
                    }
                }
                finally
                {
                    // Удаляем обработчик, чтобы завершившееся соединение не осталось
                    // подписанным на singleton-хранилище и не удерживалось в памяти.
                    _railcarWeightStorage.ResultUpdated -= OnResultUpdated;
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Передача результатов динамического взвешивания остановлена.");
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Клиент динамического взвешивания завершил соединение");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка отправки результатов динамического взвешивания");
            }
            finally
            {
                // Отмена безопасна для повторного вызова и гарантирует остановку
                // чтения команд и проверки соединения перед закрытием сокета.
                connectionCts.Cancel();

                try
                {
                    if (receiveTask != null && monitorTask != null)
                    {
                        await Task.WhenAll(receiveTask, monitorTask);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Завершение фоновых задач соединения является штатным.
                }

                client.Close();
            }
        }

        // Читает команды клиента построчно. Единственная команда этого сервера —
        // EndDynamic: после её получения отменяем все задачи текущего соединения.
        private async Task ReceiveDynamicCommandAsync(
            NetworkStream stream,
            CancellationTokenSource connectionCts,
            Func<CancellationToken, Task> sendPongAsync)
        {
            try
            {
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024,
                    leaveOpen: true);

                while (!connectionCts.IsCancellationRequested)
                {
                    string? message = await reader.ReadLineAsync(connectionCts.Token);
                    if (message == null)
                    {
                        connectionCts.Cancel();
                        return;
                    }

                    if (string.Equals(message.Trim(), "EndDynamic", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation("Получена команда EndDynamic. Соединение 5004 закрывается");
                        connectionCts.Cancel();
                        return;
                    }

                    if (string.Equals(message.Trim(), "Ping", StringComparison.OrdinalIgnoreCase))
                    {
                        // Ответ отправляется в том же соединении. SemaphoreSlim
                        // в обработчике защищает его от параллельной отправки
                        // вместе с результатом взвешивания.
                        await sendPongAsync(connectionCts.Token);
                        _logger.LogDebug("Получена команда Ping. Отправлен ответ Pong");
                        continue;
                    }

                    _logger.LogWarning("Неизвестная команда сервера динамического взвешивания: {Command}", message);
                }
            }
            catch (OperationCanceledException) when (connectionCts.IsCancellationRequested)
            {
                // Отмена означает закрытие текущего соединения.
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Клиент динамического взвешивания разорвал соединение");
                connectionCts.Cancel();
            }
        }

        // Проверяет TCP-соединение раз в пять секунд. Свойство Connected само по
        // себе не гарантирует актуальное состояние, поэтому используется Poll:
        // readable-сокет с нулевым Available означает, что клиент отключился.
        private async Task MonitorDynamicConnectionAsync(
            TcpClient client,
            CancellationTokenSource connectionCts)
        {
            try
            {
                while (!connectionCts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), connectionCts.Token);

                    if (client.Client.Poll(0, SelectMode.SelectRead) &&
                        client.Client.Available == 0)
                    {
                        _logger.LogDebug("TCP-клиент динамического взвешивания отключился");
                        connectionCts.Cancel();
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (connectionCts.IsCancellationRequested)
            {
                // Соединение закрывается другой задачей или приложением.
            }
            catch (ObjectDisposedException)
            {
                // Сокет уже закрыт обработчиком соединения.
            }
        }

        //---------------------------------------//
        // запуск сервера команд видеозаписи: StartCapture, EndCapture
        public async Task StartVideoAsync(CancellationToken cancellationToken)
        {
            try
            {
                IPAddress ipAddress = GetLocalIPAddress();
                _listenerVideo = new TcpListener(ipAddress, PortVideo);
                _listenerVideo.Start();

                _logger.LogInformation("TCP сервер команд видеозаписи запущен: {ip}:{port}", ipAddress, PortVideo);

                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        TcpClient client = await _listenerVideo.AcceptTcpClientAsync(cancellationToken);

                        await HandleClientVideoAsync(client, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Ошибка TCP сервера команд видеозаписи");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Запуск TCP-сервера команд видеозаписи отменён.");
            }
            catch (SocketException ex)
            {
                _logger.LogError(ex, "Не удалось запустить TCP-сервер команд видеозаписи на порту {Port}", PortVideo);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка запуска TCP-сервера команд видеозаписи");
            }
            finally
            {
                // При остановке TCP-сервера также завершаем запущенное приложение
                // распознавания, чтобы не оставить его работать отдельно.
                await StopRecognitionWagonAsync(CancellationToken.None);
                _listenerVideo?.Stop();
                _listenerVideo = null;
                _logger.LogInformation("TCP сервер команд видеозаписи остановлен");
            }
        }

        // Запускает TCP-сервер приёма данных распознавания на порту 5006.
        // Каждая строка от клиента должна содержать отдельный JSON-объект
        // RecognitionData и завершаться символом перевода строки.
        public async Task StartRecognitionAsync(CancellationToken cancellationToken)
        {
            try
            {
                IPAddress ipAddress = GetLocalIPAddress();
                _listenerRecognition = new TcpListener(ipAddress, PortRecognition);
                _listenerRecognition.Start();

                _logger.LogInformation(
                    "TCP сервер распознавания запущен: {ip}:{port}",
                    ipAddress,
                    PortRecognition);

                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        TcpClient client = await _listenerRecognition
                            .AcceptTcpClientAsync(cancellationToken);

                        await HandleRecognitionClientAsync(client, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Ошибка TCP-сервера распознавания");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Запуск TCP-сервера распознавания отменён");
            }
            catch (SocketException ex)
            {
                _logger.LogError(
                    ex,
                    "Не удалось запустить TCP-сервер распознавания на порту {Port}",
                    PortRecognition);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка запуска TCP-сервера распознавания");
            }
            finally
            {
                _listenerRecognition?.Stop();
                _listenerRecognition = null;
                _logger.LogInformation("TCP сервер распознавания остановлен");
            }
        }

        // Запускает TCP-сервер отправки результатов распознавания на порту 5007.
        // Каждое сообщение, принятое на порту 5006, отправляется клиенту
        // отдельной JSON-строкой с завершающим символом перевода строки.
        public async Task StartRecognitionResultAsync(CancellationToken cancellationToken)
        {
            try
            {
                IPAddress ipAddress = GetLocalIPAddress();
                _listenerRecognitionResult = new TcpListener(ipAddress, PortRecognitionResult);
                _listenerRecognitionResult.Start();

                _logger.LogInformation(
                    "TCP сервер результатов распознавания запущен: {ip}:{port}",
                    ipAddress,
                    PortRecognitionResult);

                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        TcpClient client = await _listenerRecognitionResult
                            .AcceptTcpClientAsync(cancellationToken);

                        await HandleRecognitionResultClientAsync(client, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Ошибка TCP-сервера результатов распознавания");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Запуск TCP-сервера результатов распознавания отменён");
            }
            catch (SocketException ex)
            {
                _logger.LogError(
                    ex,
                    "Не удалось запустить TCP-сервер результатов распознавания на порту {Port}",
                    PortRecognitionResult);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка запуска TCP-сервера результатов распознавания");
            }
            finally
            {
                _listenerRecognitionResult?.Stop();
                _listenerRecognitionResult = null;
                _logger.LogInformation("TCP сервер результатов распознавания остановлен");
            }
        }

        // Оставляет соединение с клиентом 5007 открытым до его отключения.
        // Передаёт только новые сообщения из очереди и отправляет Ping
        // каждые пять секунд, чтобы клиент мог контролировать соединение.
        private async Task HandleRecognitionResultClientAsync(
            TcpClient client,
            CancellationToken cancellationToken)
        {
            try
            {
                using NetworkStream stream = client.GetStream();

                // WaitToReadAsync не блокирует поток: задача завершится, когда
                // в очереди появится хотя бы одно новое RecognitionData.
                // Результат bool показывает, доступна ли очередь для чтения.
                // AsTask нужен, чтобы объединить ожидание очереди с ожиданием Ping
                // через Task.WhenAny ниже.
                Task<bool> dataTask = _recognitionResultChannel.Reader
                    .WaitToReadAsync(cancellationToken)
                    .AsTask();

                // Отдельный таймер завершится через 5 секунд и позволит отправить
                // Ping, даже если новых данных распознавания пока нет.
                Task pingTask = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);

                while (!cancellationToken.IsCancellationRequested)
                {
                    // Ждём первое из двух событий: новые данные или время Ping.
                    // Благодаря этому соединение остаётся открытым и регулярно
                    // проверяется, даже когда очередь сообщений пуста.
                    Task completedTask = await Task.WhenAny(dataTask, pingTask);

                    if (completedTask == pingTask)
                    {
                        // Запись Ping проверяет, что клиент ещё подключён.
                        // Если клиент отключился, WriteAsync выбросит исключение,
                        // после чего обработчик закроет это соединение.
                        await stream.WriteAsync(
                            Encoding.UTF8.GetBytes("Ping\n"),
                            cancellationToken);
                        await stream.FlushAsync(cancellationToken);

                        // Запускаем новый пятисекундный интервал до следующего Ping.
                        pingTask = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                        continue;
                    }

                    // Значение false означает, что очередь завершена и новых
                    // сообщений больше не будет.
                    if (!await dataTask)
                    {
                        return;
                    }

                    // Забираем только новые элементы, которые появились в очереди.
                    // Уже отправленные элементы повторно клиенту не передаются.
                    while (_recognitionResultChannel.Reader.TryRead(out RecognitionData? data))
                    {
                        string message = JsonSerializer.Serialize(data) + "\n";
                        byte[] messageBytes = Encoding.UTF8.GetBytes(message);
                        await stream.WriteAsync(messageBytes, cancellationToken);
                        await stream.FlushAsync(cancellationToken);

                        _logger.LogInformation(
                            "Данные распознавания отправлены клиенту 5007: вагон {Number}",
                            data.Number);
                    }

                    dataTask = _recognitionResultChannel.Reader
                        .WaitToReadAsync(cancellationToken)
                        .AsTask();
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Отправка данных распознавания остановлена");
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Клиент результатов распознавания завершил соединение");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка отправки результатов распознавания");
            }
            finally
            {
                client.Close();
            }
        }

        // Копирует фотографию в папку Storage и возвращает новый путь к ней.
        // Здесь собрана вся логика работы с фотографиями, чтобы обработчик TCP-сообщений
        // не занимался созданием папок и копированием файлов.
        private static async Task<string> CopyPhotoToStorageAsync(
            string sourcePhotoPath,
            CancellationToken cancellationToken)
        {
            // Если клиент прислал относительный путь, превращаем его в полный.
            string fullSourcePhotoPath = Path.GetFullPath(sourcePhotoPath);

            // Storage должна находиться рядом с приложением. Это важно для Windows-службы:
            // её текущий рабочий каталог может отличаться от каталога с программой.
            string storageDirectory = Path.Combine(AppContext.BaseDirectory, "Storage");
            Directory.CreateDirectory(storageDirectory);

            // Берём только имя файла, чтобы фотография всегда попадала прямо в Storage,
            // а вложенные каталоги из исходного пути не создавались.
            string storagePhotoPath = Path.Combine(
                storageDirectory,
                Path.GetFileName(fullSourcePhotoPath));

            // Если фотография уже находится в Storage, повторно копировать её не нужно.
            // Попытка скопировать файл в самого себя завершится ошибкой.
            if (!string.Equals(
                    fullSourcePhotoPath,
                    storagePhotoPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                // Если файл с таким именем уже есть, заменяем его новой фотографией.
                // Асинхронная запись не блокирует поток обработки TCP-клиента на время
                // копирования большой фотографии.
                await using FileStream sourceStream = new(
                    fullSourcePhotoPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    useAsync: true);
                await using FileStream storageStream = new(
                    storagePhotoPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);

                await sourceStream.CopyToAsync(storageStream, cancellationToken);
            }

            return storagePhotoPath;
        }

        // Читает построчные JSON-сообщения от одного клиента распознавания.
        private async Task HandleRecognitionClientAsync(
            TcpClient client,
            CancellationToken cancellationToken)
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024,
                    leaveOpen: false);

                while (!cancellationToken.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(cancellationToken);
                    if (line == null)
                    {
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    try
                    {
                        RecognitionData? data = JsonSerializer.Deserialize<RecognitionData>(line);
                        if (data == null)
                        {
                            _logger.LogWarning("Получено пустое сообщение распознавания");
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(data.FileNamePhoto))
                        {
                            _logger.LogWarning(
                                "В данных распознавания отсутствует имя фотографии для вагона {Number}",
                                data.Number);
                            continue;
                        }

                        // Сначала копируем фотографию и только после успешного копирования
                        // изменяем объект данных. Поэтому в список и очередь не попадёт
                        // сообщение с путём, по которому фотография фактически недоступна.
                        data.FileNamePhoto = await CopyPhotoToStorageAsync(
                            data.FileNamePhoto,
                            cancellationToken);

                        lock (_recognitionDataLock)
                        {
                            _recognitionData.Add(data);
                        }

                        // Передаём тот же объект в очередь отправки порта 5007.
                        _recognitionResultChannel.Writer.TryWrite(data);

                        _logger.LogInformation(
                            "Получены данные распознавания: вагон {Number}, файл {FileName}, время {PhotoTime}",
                            data.Number,
                            data.FileNamePhoto,
                            data.PhotoTime);
                    }
                    catch (JsonException ex)
                    {
                        _logger.LogWarning(
                            ex,
                            "Получена некорректная строка данных распознавания: {Line}",
                            line);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Приём данных распознавания остановлен");
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Клиент распознавания завершил соединение");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка обработки данных распознавания");
            }
            finally
            {
                client.Close();
            }
        }

        // приём команд клиента, в ответ на StartCapture отправляется имя файла
        private async Task HandleClientVideoAsync(TcpClient client, CancellationToken cancellationToken)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);

                while (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogInformation("Ожидание команды клиента");
                    string? message = await reader.ReadLineAsync(cancellationToken);
                    _logger.LogInformation("Получена строка: {Message}", message);
                    if (message == null)
                    {
                        return;
                    }

                    var command = message.Trim();
                    // Команды фотографии приходят в формате JSON, команды
                    // видеозаписи остаются простыми строками.
                    if (command.StartsWith('{'))
                    {
                        await HandlePhotoCommandAsync(stream, command, cancellationToken);
                    }
                    else if (string.Equals(command, "StartCapture", StringComparison.OrdinalIgnoreCase))
                    {
                        // singleton, поэтому изменение сразу видно CameraCaptureService
                        _cameraStatusVideo.CameraRun = true;
                        _cameraStatusPhoto.CaptureRun = true;
                        // сбрасываем имя прошлой записи, чтобы не отправить устаревшее
                        _cameraStatusVideo.CurrentVideoFileName = null;

                        _logger.LogInformation("Получена команда StartCapture. Запись камеры разрешена");

                        _= SendVideoFileNameOnceAsync(stream, cancellationToken);
                    }
                    else if (string.Equals(command, "EndCapture", StringComparison.OrdinalIgnoreCase)) //окончание
                    {
                        _cameraStatusVideo.CameraRun = false;
                        _cameraStatusPhoto.CaptureRun = false;
                        string response = await StopRecognitionWagonAsync(cancellationToken);
                        _logger.LogInformation("Получена команда EndCapture. Запись камеры остановлена");
                    }
                    else if (string.Equals(command, "StartRecognitionWagon", StringComparison.OrdinalIgnoreCase))
                    {
                        string response = await StartRecognitionWagonAsync();
                        await SendVideoCommandResponseAsync(stream, response, cancellationToken);
                    }
                    else if (string.Equals(command, "StopRecognitionWagon", StringComparison.OrdinalIgnoreCase))
                    {
                        string response = await StopRecognitionWagonAsync(cancellationToken);
                        await SendVideoCommandResponseAsync(stream, response, cancellationToken);
                    }
                    else
                    {
                        _logger.LogWarning("Неизвестная команда видеозаписи: {Command}", command);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // отмена при остановке приложения — штатная ситуация
                _logger.LogDebug("Передача команд видеозаписи остановлена.");
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Линия клиента команд видеозаписи разорвана");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка обработки команд видеозаписи");
            }
            finally
            {
                client.Close();
            }
        }

        // Отправляет клиенту результат выполнения команды управления Wagon.exe.
        // Каждая команда-ответ передаётся отдельной строкой.
        private static async Task SendVideoCommandResponseAsync(
            NetworkStream stream,
            string response,
            CancellationToken cancellationToken)
        {
            byte[] responseBytes = Encoding.UTF8.GetBytes(response + "\n");
            await stream.WriteAsync(responseBytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }

        // Запускает приложение распознавания вагонов по команде StartRecognitionWagon.
        // Повторная команда не создаёт второй экземпляр приложения.
        private async Task<string> StartRecognitionWagonAsync()
        {
            await _recognitionWagonLock.WaitAsync();
            try
            {
                if (_recognitionWagonProcess != null && !_recognitionWagonProcess.HasExited)
                {
                    _logger.LogInformation("Приложение распознавания вагонов уже запущено");
                    return "RecognitionWagonAlreadyRunning";
                }

                if (!File.Exists(RecognitionWagonPath))
                {
                    _logger.LogError(
                        "Приложение распознавания вагонов не найдено: {Path}",
                        RecognitionWagonPath);
                    return "RecognitionWagonStartFailed";
                }

                try
                {
                    _recognitionWagonProcess = Process.Start(new ProcessStartInfo
                    {
                        FileName = RecognitionWagonPath,
                        WorkingDirectory = Path.GetDirectoryName(RecognitionWagonPath)!,
                        UseShellExecute = true
                    });

                    _logger.LogInformation(
                        "Приложение распознавания вагонов запущено: {Path}",
                        RecognitionWagonPath);
                    return "RecognitionWagonStarted";
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Не удалось запустить приложение распознавания вагонов: {Path}",
                        RecognitionWagonPath);
                    _recognitionWagonProcess?.Dispose();
                    _recognitionWagonProcess = null;
                    return "RecognitionWagonStartFailed";
                }
            }
            finally
            {
                _recognitionWagonLock.Release();
            }
        }

        // Останавливает приложение распознавания вагонов по команде
        // StopRecognitionWagon или при остановке TCP-сервера.
        private async Task<string> StopRecognitionWagonAsync(CancellationToken cancellationToken)
        {
            await _recognitionWagonLock.WaitAsync(cancellationToken);
            try
            {
                if (_recognitionWagonProcess == null)
                {
                    _logger.LogInformation("Приложение распознавания вагонов не запущено");
                    return "RecognitionWagonNotRunning";
                }

                Process process = _recognitionWagonProcess;
                _recognitionWagonProcess = null;
                try
                {
                    if (!process.HasExited)
                    {
                        process.CloseMainWindow();

                        Task exitTask = process.WaitForExitAsync(cancellationToken);
                        Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                        if (await Task.WhenAny(exitTask, timeoutTask) != exitTask)
                        {
                            _logger.LogWarning(
                                "Приложение распознавания не завершилось штатно. Выполняется принудительная остановка");
                            process.Kill(entireProcessTree: true);
                            await process.WaitForExitAsync(cancellationToken);
                        }
                    }

                    _logger.LogInformation("Приложение распознавания вагонов остановлено");
                    return "RecognitionWagonStopped";
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Не удалось остановить приложение распознавания вагонов");
                    return "RecognitionWagonStopFailed";
                }
                finally
                {
                    process.Dispose();
                }
            }
            finally
            {
                _recognitionWagonLock.Release();
            }
        }

        // Обрабатывает JSON-команду клиента на создание одной фотографии.
        // Запрос передаётся в общий статус CameraStatusPhoto, который читает
        // задача камеры типа photo, после чего клиенту отправляется JSON-ответ.
        private async Task HandlePhotoCommandAsync(
            NetworkStream stream,
            string message,
            CancellationToken cancellationToken)
        {
            PhotoCaptureRequestModel? request;

            try
            {
                request = JsonSerializer.Deserialize<PhotoCaptureRequestModel>(message);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Получена некорректная JSON-команда: {Message}", message);
                await SendPhotoResponseAsync(stream, false, null, null, cancellationToken);
                return;
            }

            if (request == null ||
                !string.Equals(request.Command, PhotoCommandName, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Неизвестная JSON-команда: {Message}", message);
                await SendPhotoResponseAsync(stream, false, request?.RequestId, null, cancellationToken);
                return;
            }

            if (string.IsNullOrWhiteSpace(request.RequestId))
            {
                // Без requestId клиент не сможет сопоставить ответ со своей командой.
                _logger.LogWarning("Команда {Command} получена без requestId", PhotoCommandName);
                await SendPhotoResponseAsync(stream, false, null, null, cancellationToken);
                return;
            }

            _logger.LogInformation(
                "Получена команда {Command}. RequestId: {RequestId}",
                PhotoCommandName,
                request.RequestId);

            // Регистрируем запрос до ожидания, чтобы задача камеры успела его увидеть.
            var captureTask = _cameraStatusPhoto.RequestPhotoAsync(request.RequestId);

            string? fileName = null;

            try
            {
                fileName = await captureTask.WaitAsync(PhotoCaptureTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                // Камера не ответила за отведённое время (нет связи или камера
                // типа photo не настроена), клиент получает success = false.
                _logger.LogWarning(
                    "Фотография не создана за {Seconds} секунд. RequestId: {RequestId}",
                    PhotoCaptureTimeout.TotalSeconds,
                    request.RequestId);
            }

            var success = !string.IsNullOrEmpty(fileName);
            if (success)
            {
                _logger.LogInformation(
                    "Клиенту отправлено имя фотографии: {FileName}. RequestId: {RequestId}",
                    fileName,
                    request.RequestId);
            }

            await SendPhotoResponseAsync(stream, success, request.RequestId, fileName, cancellationToken);
        }

        // Отправляет клиенту JSON-ответ на команду создания фотографии.
        private static async Task SendPhotoResponseAsync(
            NetworkStream stream,
            bool success,
            string? requestId,
            string? fileName,
            CancellationToken cancellationToken)
        {
            var response = new PhotoCaptureResponseModel
            {
                Success = success,
                RequestId = requestId,
                FileName = fileName
            };

            // Перевод строки завершает ответ, поэтому клиент может читать
            // сообщения построчно, как и команды видеозаписи.
            var json = JsonSerializer.Serialize(response);
            byte[] buffer = Encoding.UTF8.GetBytes(json + "\n");

            await stream.WriteAsync(buffer, cancellationToken);
        }

        // ждёт начала записи и отправляет путь файла один раз
        private async Task SendVideoFileNameOnceAsync(
            NetworkStream stream,
            CancellationToken cancellationToken)
        {
            // путь появится после подключения камеры, ждём максимум 30 секунд
            var maxWaitTime = TimeSpan.FromSeconds(30);
            var waitStarted = Stopwatch.StartNew();

            while (string.IsNullOrEmpty(_cameraStatusVideo.CurrentVideoFileName) &&
                   _cameraStatusVideo.CameraRun &&
                   waitStarted.Elapsed < maxWaitTime)
            {
                await Task.Delay(100, cancellationToken);
            }

            var videoFileName = _cameraStatusVideo.CurrentVideoFileName;
            if (string.IsNullOrEmpty(videoFileName))
            {
                // камера не начала запись — повтор возможен только по новому StartCapture
                _logger.LogWarning("Путь файла записи не получен за {Seconds} секунд", maxWaitTime.TotalSeconds);
                return;
            }

            // префикс отличает ответ от прочих протоколов
            byte[] videoBuffer = Encoding.UTF8.GetBytes("VideoFile:" + videoFileName + "\n");
            await stream.WriteAsync(videoBuffer, cancellationToken);

            // обнуляем сразу после отправки — имя уходит только один раз
            _cameraStatusVideo.CurrentVideoFileName = null;

            _logger.LogInformation("Клиенту отправлен путь файла записи: {FilePath}", videoFileName);
        }

        //получение IP
        private static IPAddress GetLocalIPAddress()
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                    ni.NetworkInterfaceType != NetworkInterfaceType.Ethernet)
                    continue;

                var properties = ni.GetIPProperties();

                // Проверяем наличие шлюза по умолчанию
                if (!properties.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(IPAddress.Any)))
                    continue;

                foreach (var address in properties.UnicastAddresses)
                {
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(address.Address))
                    {
                        return address.Address;
                    }
                }
            }

            throw new Exception("Основной локальный IPv4 адрес не найден.");
        }

        //---------------------------------------//
        //запуск сервера отправки данных кода АЦП на клиент
        public async Task StartPNAsync(CancellationToken cancellationToken)
        {
            try
            {
                // Получаем локальный IP и запускаем отдельный сервер PN.
                IPAddress ipAddress = GetLocalIPAddress();
                _listenerPN = new TcpListener(ipAddress, PortPN);
                _listenerPN.Start();

                _logger.LogInformation("TCP сервер PN запущен: {ip}:{port}", ipAddress, PortPN);

                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        TcpClient client = await _listenerPN.AcceptTcpClientAsync(cancellationToken);

                        await HandleClientCodeACPPNAsync(client, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Ошибка TCP сервера PN");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Запуск TCP-сервера PN отменён.");
            }
            catch (SocketException ex)
            {
                _logger.LogError(ex, "Не удалось запустить TCP-сервер PN на порту {Port}", PortPN);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка запуска TCP-сервера PN");
            }
            finally
            {
                // Важно останавливать _listenerPN, а не listener сервера веса.
                _listenerPN?.Stop();
                _listenerPN = null;
                _logger.LogInformation("TCP сервер PN остановлен");
            }
        }
        //отправка данных кода АЦП на клиент
        private async Task HandleClientCodeACPPNAsync(TcpClient client, CancellationToken cancellationToken)
        {
            try
            {
                IPEndPoint? remote = client.Client.RemoteEndPoint as IPEndPoint;
                NetworkStream stream = client.GetStream();
                while (!cancellationToken.IsCancellationRequested)
                {
                    //формировани строки для клиента
                    byte[] buffer = Encoding.UTF8.GetBytes(_storageCalibration.GetMessage() + "\n");

                    await stream.WriteAsync(buffer, cancellationToken);

                    //_logger.LogInformation("Сообщение отправлено");

                    await Task.Delay(200, cancellationToken);
                }

            }
            catch (OperationCanceledException)
            {
                // Отмена передачи PN при остановке приложения является штатной
                // ситуацией и не должна записываться как ошибка.
                _logger.LogDebug("Передача кодов АЦП TCP-клиенту остановлена.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка отправки");
            }
            finally
            {
                client.Close();
            }
        }
    }
}
