namespace Bliss.ProjectRule.Analyzer
{
    public static class DiagnosticIds
    {
        //Project Rule
        public const string MemberVisibleToRuleId = "BLISS_0001";
        public const string DisableNewAnalyzerRuleId = "BLIS_0002";
        public const string ENTITY_UPDATE_REGISTRATION_RULE_ID = "BLISS_0003";
        public const string ETTASK_THREAD_POOL_RULE_ID = "BLISS_0004";
        /// <summary>实体树访问约束诊断标识。</summary>
        public const string TREE_ACCESS_CONSTRAINT_RULE_ID = "BLISS_0005";
        /// <summary>实体树拥有约束诊断标识。</summary>
        public const string OWNERSHIP_CONSTRAINT_RULE_ID = "BLISS_0006";

        //Generator Rule
        public const string EntitySystemOfRuleId = "BLISS_GEN_0001";
        public const string EntitySystemMethodRuleId = "BLISS_GEN_0002";
    }
}