using LowCodeApp.Server.Extras;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;

namespace LowCodeApp.Server.Infrastructure
{
    public class DataService : IAuthenticationContext, IAsyncDisposable
    {
        //NetSuite のデータソースはコネクターが、それ以外は DB が受け持つ。
        //ユーザーモジュールを NetSuite の employee にするときも、ログイン (LoginAccountStore など) にこれを渡せばよい
        public DbAccessor DbAccess { get; }
        public TemporaryFileManager TemporaryFileManager { get; }
        public CustomizedModuleDataIO ModuleDataIO { get; }
        //このリクエストが使うデザイン (最初に参照した時点の版に固定)
        public RequestDesign Design { get; }
        readonly IHttpContextAccessor? _httpContextAccessor;
        readonly string? _fixedUserId;
        //NetSuiteLogin の UseUserAccess が true なら、NetSuite のアカウントでログインした人の要求はその人のトークン (その人の NetSuite のロールの権限) で読み書きする。
        //それ以外 (パスワードでのログイン・ジョブなどの要求の外) はデータソースの接続 (連携用のロール) のまま
        static readonly NetSuiteUserAccess _netSuiteUserAccess = new(SystemConfig.Instance.NetSuiteLogin);

        public DataService(IHttpContextAccessor? httpContextAccessor = null, RequestDesign? design = null)
        {
            _httpContextAccessor = httpContextAccessor;
            Design = design ?? new RequestDesign();
            //NetSuite のデータソースはコネクターが受け持つ。表の定義は配られたデザインのメタ情報のファイルから読む
            var metadataFile = NetSuiteMetadataFile.FromDeployedDesign(SystemConfig.Instance.DesignFileDirectory);
            DbAccess = new DbAccessor(SystemConfig.Instance.DataSources)
            {
                Connectors = NetSuiteConnection.FromDataSources(SystemConfig.Instance.DataSources)
                    .Select(e => new NetSuiteConnector(_netSuiteUserAccess.Apply(e, httpContextAccessor), metadataFile)).ToArray(),
            };
            TemporaryFileManager = new TemporaryFileManager(DbAccess, SystemConfig.Instance.TemporaryFileTableInfo, FileStorageTable.Storages, this);
            ModuleDataIO = new CustomizedModuleDataIO(Design.DesignData, this, DbAccess, TemporaryFileManager);
        }

        //リクエストの外 (ジョブなど) で、そのユーザーの権限で使う DataService
        public DataService(string userId) : this(httpContextAccessor: null)
            => _fixedUserId = userId;

        public Task<string> GetCurrentUserIdAsync()
            => Task.FromResult(_fixedUserId ?? LoginPrincipal.GetUserId(_httpContextAccessor?.HttpContext?.User));

        public async ValueTask DisposeAsync()
            => await DbAccess.DisposeAsync();
    }
}
