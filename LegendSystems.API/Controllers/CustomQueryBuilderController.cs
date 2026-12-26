
using DevExpress.AspNetCore.Reporting.QueryBuilder;
using DevExpress.AspNetCore.Reporting.QueryBuilder.Native.Services;
using Microsoft.AspNetCore.Mvc;

namespace LegendSystems.API.Controllers
{
    [ApiExplorerSettings(IgnoreApi = true)]
    [Route("DXXQB")]
    public class CustomQueryBuilderController
        : QueryBuilderController
    {
        public CustomQueryBuilderController(
            IQueryBuilderMvcControllerService controllerService)
            : base(controllerService)
        {
        }
    }
}
