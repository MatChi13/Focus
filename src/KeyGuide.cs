using System;
using System.Collections.Generic;

namespace Focus
{
    // Only fixed public pages can be opened from the guide. Neither the key
    // field nor an editable model name is used to construct a link.
    internal sealed class KeyGuide
    {
        internal readonly string Portal, First, Second, Note;
        internal readonly Uri Keys, Help;

        private KeyGuide(string portal,string keys,string help,string first,string second,string note)
        {
            Portal=portal;
            Keys=new Uri(keys);
            Help=new Uri(help);
            First=first;
            Second=second;
            Note=note;
        }

        private static readonly Dictionary<Mode,KeyGuide> Guides=new Dictionary<Mode,KeyGuide> {
            {Mode.Balance,new KeyGuide("OpenAI Platform",
                "https://platform.openai.com/api-keys",
                "https://help.openai.com/en/articles/9186755-managing-projects-in-the-api-platform",
                "Войдите в OpenAI Platform. Выберите проект и откройте API keys.",
                "Нажмите Create new secret key, задайте имя и сразу скопируйте секретный ключ.",
                "Один ключ подходит для всех трёх режимов OpenAI. Запросы к API оплачиваются отдельно от подписки ChatGPT.")},
            {Mode.GigaChat,new KeyGuide("Сбер Studio",
                "https://developers.sber.ru/studio/",
                "https://developers.sber.ru/docs/ru/gigachat/quickstart/ind-using-api",
                "Войдите в Studio по Сбер ID. Откройте проект GigaChat API для физлица или создайте его в разделе «AI-модели».",
                "В разделе «Настройки API» нажмите «Получить ключ». Скопируйте целиком поле Authorization Key.",
                "Проверьте тип проекта GIGACHAT_API_PERS. Отдельные Client ID, Client Secret и временный токен доступа не подойдут.")},
            {Mode.Gemini,new KeyGuide("Google AI Studio",
                "https://aistudio.google.com/apikey",
                "https://ai.google.dev/gemini-api/docs/api-key",
                "Войдите в Google AI Studio с аккаунтом Google. Откройте API keys и нажмите Create API key.",
                "Назовите ключ, выберите или создайте проект Google Cloud. Подтвердите создание и скопируйте ключ.",
                "Если проект не виден, импортируйте его в Projects. При ошибке 401 сразу после выпуска подождите минуту и попробуйте снова.")},
            {Mode.Claude,new KeyGuide("Claude Console",
                "https://platform.claude.com/keys/api-keys",
                "https://platform.claude.com/docs/en/get-api-key",
                "Войдите в Claude Console. Откройте API keys → Create key. Если появится выбор, нажмите Somewhere else.",
                "Назовите ключ. В Scope выберите конкретное рабочее пространство. Создайте и скопируйте Developer API key.",
                "Для Фокуса нужен ключ рабочего пространства. Ключи с областью Organization и ключи администратора не подходят.")},
            {Mode.DeepSeek,new KeyGuide("DeepSeek Platform",
                "https://platform.deepseek.com/api_keys",
                "https://api-docs.deepseek.com/",
                "Войдите в DeepSeek Platform и откройте раздел API keys.",
                "Создайте новый ключ, укажите имя, например Focus, и скопируйте ключ целиком.",
                "Проверьте остаток средств в кабинете API. Для разных доступных моделей DeepSeek можно использовать один ключ.")},
            {Mode.OpenRouter,new KeyGuide("OpenRouter",
                "https://openrouter.ai/settings/keys",
                "https://learn.openrouter.ai/courses/first-request/create-an-api-key",
                "Войдите в OpenRouter. Выберите рабочее пространство и откройте API keys → Create.",
                "Задайте имя, при желании ограничьте расходы в Credit limit. Нажмите Create и сразу скопируйте ключ.",
                "Для Qwen и других моделей через OpenRouter нужен ключ OpenRouter. В поле «Модель» укажите идентификатор из каталога.")},
        };

        internal static KeyGuide For(Mode mode)
        {
            KeyGuide result;
            Guides.TryGetValue(Provider.IsOpenAI(mode)?Mode.Balance:mode,out result);
            return result;
        }
    }
}
