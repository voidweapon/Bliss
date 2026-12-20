using Bliss;
using Bliss.Core;
using System.Runtime.ExceptionServices;

namespace Bliss.Tests;

internal static class EntityViewTestFixture
{
    internal static (TypeManager typeManager, EntitySystemManager entitySystemManager, Root root) create(
        int id, int zone, string name, Func<Root>? rootFactory = null, Func<TypeManager>? typeManagerFactory = null)
    {
        TypeManager typeManager = typeManagerFactory == null ? new TypeManager() : typeManagerFactory();
        EntitySystemManager? entitySystemManager = null;
        try
        {
            typeManager.Init(new List<System.Reflection.Assembly>
            {
                typeof(Entity).Assembly,
                typeof(EntityViewTestFixture).Assembly,
            });
            typeManager.Register();

            entitySystemManager = new EntitySystemManager();
            entitySystemManager.Init();
            entitySystemManager.Register();
            Root root = rootFactory == null
                ? RootTestHelper.createManualRoot(id, zone, ELogicSceneType.Main, name) : rootFactory();
            return (typeManager, entitySystemManager, root);
        }
        // exception-rule: R2 — Roll back partial fixture initialization and preserve both failures.
        catch (Exception failure)
        {
            try
            {
                dispose(null, entitySystemManager, typeManager);
            }
            // exception-rule: R2 — Do not hide either initialization or rollback failure.
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Entity test fixture initialization and cleanup failed.", failure, cleanupFailure);
            }
            throw;
        }
    }

    internal static void dispose(
        Root? root, EntitySystemManager? entitySystemManager, TypeManager? typeManager, Action? afterRoot = null)
    {
        List<Exception> failures = new List<Exception>();
        if (root != null) captureCleanup(root.Dispose, failures);
        if (afterRoot != null)
        {
            captureCleanup(afterRoot, failures);
        }
        if (entitySystemManager != null) captureCleanup(entitySystemManager.Dispose, failures);
        if (typeManager != null) captureCleanup(typeManager.Dispose, failures);

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
        if (failures.Count > 1)
        {
            throw new AggregateException("Entity test fixture cleanup failed.", failures);
        }
    }

    private static void captureCleanup(Action cleanup, List<Exception> failures)
    {
        try
        {
            cleanup();
        }
        // exception-rule: R2 — Finish fixture cleanup and report every failure.
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }
}
